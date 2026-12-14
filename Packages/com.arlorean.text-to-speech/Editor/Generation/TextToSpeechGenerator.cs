using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace TextToSpeech.Editor
{
    public sealed class GenerationOutcome
    {
        public readonly List<VomlDiagnostic> Diagnostics = new();
        public GeneratedTake Take;      // null on failure
        public bool Success => Take != null;
    }

    public enum TakeStatus { NeverGenerated, UpToDate, Changed }

    public static class TextToSpeechGenerator
    {
        static readonly Dictionary<DialogueLine, CancellationTokenSource> s_Running = new();

        /// <summary>The most recent outcome per line, so a rebuilt inspector can still show it.</summary>
        static readonly Dictionary<DialogueLine, GenerationOutcome> s_LastOutcome = new();

        public static event Action<DialogueLine> StateChanged;

        public static bool IsRunning(DialogueLine line) => s_Running.ContainsKey(line);
        public static void Cancel(DialogueLine line) { if (s_Running.TryGetValue(line, out var cts)) cts.Cancel(); }
        public static GenerationOutcome LastOutcome(DialogueLine line) => s_LastOutcome.TryGetValue(line, out var o) ? o : null;

        public static string ComputeChangeHash(DialogueLine line) => ChangeHash.Compute(line);

        public static TakeStatus GetStatus(DialogueLine line)
        {
            var current = CurrentTake(line);
            if (current == null) return TakeStatus.NeverGenerated;
            return current.changeHash == ComputeChangeHash(line) ? TakeStatus.UpToDate : TakeStatus.Changed;
        }

        /// <summary>The take whose clip is currentClip, falling back to the newest take.</summary>
        public static GeneratedTake CurrentTake(DialogueLine line)
        {
            if (line.takes == null || line.takes.Count == 0) return null;
            for (var i = line.takes.Count - 1; i >= 0; i--)
                if (line.takes[i].clip != null && line.takes[i].clip == line.currentClip) return line.takes[i];
            return line.takes[^1];
        }

        /// <summary>Parses and translates without any network call.</summary>
        public static TtsRequest PreviewRequest(DialogueLine line, List<VomlDiagnostic> diagnostics) =>
            BuildRequest(line.actor, line.ResolvedBackend, line.markup, line.direction, TextToSpeechSettings.Instance, diagnostics);

        /// <summary>Parse → translate, no network. Returns null when it adds an error.</summary>
        public static TtsRequest BuildRequest(VoiceActor actor, TtsBackendId backendId, string markup, string direction,
            TextToSpeechSettings settings, List<VomlDiagnostic> diagnostics)
        {
            if (actor == null) diagnostics.Add(VomlDiagnostic.Error("Choose a Voice Actor for this line."));
            var doc = VomlParser.Parse(markup, diagnostics);
            if (diagnostics.HasErrors()) return null;
            var request = TtsBackendRegistry.Get(backendId).Translator.Translate(doc, TtsLineContext.For(actor, direction, settings), diagnostics);
            return diagnostics.HasErrors() ? null : request;
        }

        /// <summary>
        /// Parse → translate → send, without a DialogueLine and without saving anything (Test voice, smoke test).
        /// Returns null when it adds an error; throws only OperationCanceledException.
        /// </summary>
        public static async Task<TtsResult> SynthesizeAsync(VoiceActor actor, TtsBackendId backendId, string markup, string direction,
            List<VomlDiagnostic> diagnostics, CancellationToken ct)
        {
            var request = BuildRequest(actor, backendId, markup, direction, TextToSpeechSettings.Instance, diagnostics);
            if (request == null) return null;
            var backend = TtsBackendRegistry.Get(backendId);
            if (!backend.IsConfigured(out var problem))
            {
                diagnostics.Add(VomlDiagnostic.Error(problem));
                return null;
            }
            return await SendAsync(backend, request, diagnostics, ct);
        }

        /// <summary>The one place requests go out. Returns null when it adds an error; throws only OperationCanceledException.</summary>
        static async Task<TtsResult> SendAsync(ITtsBackend backend, TtsRequest request, List<VomlDiagnostic> diagnostics, CancellationToken ct)
        {
            try
            {
                var result = await backend.SendAsync(request, ct);
                result.Request = request;
                try
                {
                    UsageTally.Add(backend.Id, UsageTally.CountCharacters(backend.Id, request));
                    if (result.OutputTokens is int tokens) UsageTally.AddCalibration(request.Model, WavUtility.Duration(result.Wav), tokens);
                }
                catch (Exception e) { UnityEngine.Debug.LogWarning($"Text to Speech: couldn't update the usage tally. {e.Message}"); }
                return result;
            }
            catch (OperationCanceledException) { throw; }
            catch (TtsException e)
            {
                diagnostics.Add(VomlDiagnostic.Error(e.Message));
            }
            catch (Exception e)
            {
                diagnostics.Add(VomlDiagnostic.Error($"{e.GetType().Name}: {e.Message}"));
                UnityEngine.Debug.LogException(e);
            }
            return null;
        }

        /// <summary>Parse → translate → send → store → record take. Never throws; failures are reported as diagnostics.</summary>
        public static async Task<GenerationOutcome> GenerateAsync(DialogueLine line, CancellationToken ct = default)
        {
            var outcome = new GenerationOutcome();
            if (IsRunning(line))
            {
                outcome.Diagnostics.Add(VomlDiagnostic.Error("This line is already generating."));
                return outcome;
            }

            var backend = TtsBackendRegistry.Get(line.ResolvedBackend);
            var settings = TextToSpeechSettings.Instance;
            var request = BuildRequest(line.actor, backend.Id, line.markup, line.direction, settings, outcome.Diagnostics);
            if (request == null) return Finish(line, outcome);
            if (!backend.IsConfigured(out var problem))
            {
                outcome.Diagnostics.Add(VomlDiagnostic.Error(problem));
                return Finish(line, outcome);
            }

            var hash = ComputeChangeHash(line);
            var markup = line.markup;
            var direction = line.direction;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            s_Running[line] = cts;
            StateChanged?.Invoke(line);

            var progressId = Progress.Start($"Text to Speech: {line.name}", $"{backend.DisplayName} · {request.Voice}", Progress.Options.Indefinite);
            Progress.RegisterCancelCallback(progressId, () => { cts.Cancel(); return true; });
            try
            {
                var result = await SendAsync(backend, request, outcome.Diagnostics, cts.Token);
                if (result == null)
                {
                    Progress.Finish(progressId, Progress.Status.Failed);
                    return Finish(line, outcome);
                }
                var created = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                var meta = BuildMetadata(backend.Id, result, markup, direction, line.actor, line, line.name, created, settings);
                var clip = ClipStore.SaveTake(result.Wav, backend.Id, request.Model, request.Voice, markup, settings, meta);
                var take = new GeneratedTake
                {
                    clip = clip,
                    backend = backend.Id,
                    model = request.Model,
                    voice = request.Voice,
                    changeHash = hash,
                    markupSnapshot = markup,
                    directionSnapshot = direction,
                    createdUtc = created,
                    captions = meta.captions,
                };
                ApplyCost(take, meta.cost);
                Undo.RecordObject(line, "Generate Speech");
                line.takes.Add(take);
                line.currentClip = clip;
                EditorUtility.SetDirty(line);
                AssetDatabase.SaveAssetIfDirty(line);
                outcome.Take = take;
                outcome.Diagnostics.Add(VomlDiagnostic.Info($"Generated {clip.name} in {result.ElapsedMs / 1000f:0.0} s · {CostEstimator.Describe(meta.cost)}."));
                Progress.Finish(progressId);
            }
            catch (OperationCanceledException)
            {
                outcome.Diagnostics.Add(VomlDiagnostic.Info("Generation cancelled."));
                Progress.Finish(progressId, Progress.Status.Canceled);
            }
            catch (Exception e)
            {
                // Saving or importing the clip failed; send errors are already in the diagnostics.
                outcome.Diagnostics.Add(VomlDiagnostic.Error($"{e.GetType().Name}: {e.Message}"));
                UnityEngine.Debug.LogException(e);
                Progress.Finish(progressId, Progress.Status.Failed);
            }
            finally
            {
                s_Running.Remove(line);
            }
            return Finish(line, outcome);
        }

        static string GuidOf(UnityEngine.Object asset)
        {
            var path = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            return string.IsNullOrEmpty(path) ? "" : AssetDatabase.AssetPathToGUID(path);
        }

        /// <summary>
        /// What gets embedded in a new clip: who and what made it, timed captions from the markup aligned to the audio,
        /// and the actual cost. <paramref name="line"/> is null for samples.
        /// </summary>
        public static WavMetadata BuildMetadata(TtsBackendId id, TtsResult result, string markup, string direction, VoiceActor actor,
            DialogueLine line, string lineName, string createdUtc, TextToSpeechSettings settings)
        {
            var doc = VomlParser.Parse(markup ?? "", new List<VomlDiagnostic>());
            var duration = WavUtility.Duration(result.Wav);
            return new WavMetadata
            {
                backend = id.ToString(),
                model = result.Request?.Model,
                voice = result.Request?.Voice,
                actorName = actor != null ? actor.name : null,
                actorGuid = GuidOf(actor),
                lineName = lineName,
                lineGuid = GuidOf(line),
                markup = markup,
                direction = direction,
                createdUtc = createdUtc,
                durationSec = duration,
                captions = CaptionBuilder.Build(doc, result.Wav),
                cost = CostEstimator.Actual(result, id, duration, settings),
            };
        }

        /// <summary>Copies a cost onto a take's serialized fields.</summary>
        public static void ApplyCost(GeneratedTake take, CostRecord cost)
        {
            take.costUsd = cost != null && cost.IsKnown ? cost.usd : -1;
            take.costBasis = cost?.basis ?? CostRecord.Unknown;
            take.inputTokens = cost?.inputTokens ?? 0;
            take.outputTokens = cost?.outputTokens ?? 0;
            take.billedCharacters = cost?.characters ?? 0;
        }

        /// <summary>The pre-send cost estimate of a request (no network): Azure voices use their listed words per minute.</summary>
        public static CostEstimate EstimateCost(TtsRequest request, TtsBackendId id, string markup, TextToSpeechSettings settings)
        {
            if (request == null) return null;
            var doc = VomlParser.Parse(markup ?? "", new List<VomlDiagnostic>());
            int? wpm = null;
            if (id == TtsBackendId.Azure && AzureVoiceCatalog.IsLoaded && AzureVoiceCatalog.Find(request.Voice) is { WordsPerMinute: > 0 } v)
                wpm = v.WordsPerMinute;
            return CostEstimator.Estimate(request, id, doc, wpm, settings);
        }

        static GenerationOutcome Finish(DialogueLine line, GenerationOutcome outcome)
        {
            s_LastOutcome[line] = outcome;
            StateChanged?.Invoke(line);
            return outcome;
        }
    }
}
