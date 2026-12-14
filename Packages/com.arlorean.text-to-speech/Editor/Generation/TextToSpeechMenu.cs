using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TextToSpeech.Editor
{
    /// <summary>Tools › Text to Speech: batch generation of stale lines and a smoke test of every configured service.</summary>
    static class TextToSpeechMenu
    {
        const string k_Menu = "Tools/Text to Speech/";
        const string k_SmokeText = "Text to speech smoke test.";

        static bool s_BatchRunning;

        internal sealed class BatchSummary
        {
            public int UpToDate, Generated;
            public bool Cancelled;
            public double EstimatedUsd, ActualUsd;
            public int UnknownCosts;
            public readonly List<string> Skipped = new();
            public readonly List<string> Failed = new();

            public override string ToString()
            {
                var sb = new StringBuilder($"Text to Speech: generated {Generated}, skipped {Skipped.Count}, failed {Failed.Count}");
                sb.Append($" ({UpToDate} already up to date){(Cancelled ? " — cancelled" : "")}.");
                if (Generated > 0)
                    sb.Append($" Cost {CostRecord.FormatUsd(ActualUsd)} (estimated ≈ {CostRecord.FormatUsd(EstimatedUsd)}")
                      .Append(UnknownCosts > 0 ? $"; {UnknownCosts} unknown)." : ").");
                foreach (var s in Skipped) sb.Append("\n  Skipped ").Append(s);
                foreach (var f in Failed) sb.Append("\n  Failed ").Append(f);
                return sb.ToString();
            }
        }

        static DialogueLine[] SelectedLines() => Selection.GetFiltered<DialogueLine>(SelectionMode.Assets | SelectionMode.DeepAssets);

        [MenuItem(k_Menu + "Generate Stale Lines in Selection")]
        static async void GenerateStaleInSelection() => await GenerateStaleAsync(SelectedLines());

        [MenuItem(k_Menu + "Generate Stale Lines in Selection", true)]
        static bool ValidateGenerateStaleInSelection() => !s_BatchRunning && SelectedLines().Length > 0;

        [MenuItem(k_Menu + "Generate All Stale Lines in Project")]
        static async void GenerateAllStale() =>
            await GenerateStaleAsync(AssetDatabase.FindAssets("t:" + nameof(DialogueLine))
                .Select(guid => AssetDatabase.LoadAssetAtPath<DialogueLine>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(line => line != null)
                .ToList());

        [MenuItem(k_Menu + "Generate All Stale Lines in Project", true)]
        static bool ValidateGenerateAllStale() => !s_BatchRunning;

        /// <summary>
        /// Generates every line whose status isn't Up to date, one at a time, under one cancellable progress item.
        /// Lines with errors or an unconfigured backend are skipped. Logs and returns a summary.
        /// </summary>
        internal static async Task<BatchSummary> GenerateStaleAsync(IEnumerable<DialogueLine> lines)
        {
            var summary = new BatchSummary();
            if (s_BatchRunning)
            {
                Debug.LogWarning("Text to Speech: a batch is already running.");
                return summary;
            }

            var all = lines.Distinct().ToList();
            var stale = all.Where(l => TextToSpeechGenerator.GetStatus(l) != TakeStatus.UpToDate).ToList();
            summary.UpToDate = all.Count - stale.Count;

            var settings = TextToSpeechSettings.Instance;
            foreach (var line in stale)
            {
                var request = TextToSpeechGenerator.PreviewRequest(line, new List<VomlDiagnostic>());
                var estimate = TextToSpeechGenerator.EstimateCost(request, line.ResolvedBackend, line.markup, settings);
                if (estimate != null) summary.EstimatedUsd += estimate.usd;
            }
            if (stale.Count > 0)
                Debug.Log($"Text to Speech: generating {stale.Count} stale line{(stale.Count == 1 ? "" : "s")}, estimated ≈ {CostRecord.FormatUsd(summary.EstimatedUsd)} " +
                          "(list prices, before any free allowance).");

            s_BatchRunning = true;
            using var cts = new CancellationTokenSource();
            var progressId = Progress.Start("Text to Speech: stale lines", $"{stale.Count} to generate");
            Progress.RegisterCancelCallback(progressId, () => { cts.Cancel(); return true; });
            try
            {
                for (var i = 0; i < stale.Count; i++)
                {
                    if (cts.IsCancellationRequested) { summary.Cancelled = true; break; }
                    var line = stale[i];
                    Progress.Report(progressId, i, stale.Count, line.name);

                    var diagnostics = new List<VomlDiagnostic>();
                    if (TextToSpeechGenerator.PreviewRequest(line, diagnostics) == null)
                    {
                        summary.Skipped.Add($"{line.name}: {FirstError(diagnostics)}");
                        continue;
                    }
                    if (!TtsBackendRegistry.Get(line.ResolvedBackend).IsConfigured(out var problem))
                    {
                        summary.Skipped.Add($"{line.name}: {problem}");
                        continue;
                    }

                    var outcome = await TextToSpeechGenerator.GenerateAsync(line, cts.Token);
                    if (outcome.Success)
                    {
                        summary.Generated++;
                        if (outcome.Take.costUsd >= 0) summary.ActualUsd += outcome.Take.costUsd;
                        else summary.UnknownCosts++;
                    }
                    else if (cts.IsCancellationRequested) { summary.Cancelled = true; break; }
                    else summary.Failed.Add($"{line.name}: {FirstError(outcome.Diagnostics)}");
                }
                Progress.Report(progressId, stale.Count, stale.Count);
                Progress.Finish(progressId, summary.Cancelled ? Progress.Status.Canceled
                    : summary.Failed.Count > 0 ? Progress.Status.Failed : Progress.Status.Succeeded);
            }
            catch (Exception e)
            {
                Progress.Finish(progressId, Progress.Status.Failed);
                Debug.LogException(e);
            }
            finally
            {
                s_BatchRunning = false;
            }

            if (summary.Failed.Count > 0) Debug.LogWarning(summary.ToString());
            else Debug.Log(summary.ToString());
            return summary;
        }

        static string FirstError(List<VomlDiagnostic> diagnostics)
        {
            foreach (var d in diagnostics)
                if (d.Level == DiagnosticLevel.Error) return d.Message;
            return "unknown error";
        }

        [MenuItem(k_Menu + "Smoke Test")]
        static async void SmokeTest() => await SmokeTestAsync();

        /// <summary>Speaks one short sentence on every configured service with default voices; saves nothing.</summary>
        internal static async Task<List<string>> SmokeTestAsync()
        {
            var results = new List<string>();
            var actor = ScriptableObject.CreateInstance<VoiceActor>();
            actor.name = "Smoke Test";
            actor.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                foreach (var backend in TtsBackendRegistry.All)
                {
                    if (!backend.IsConfigured(out var problem))
                    {
                        results.Add($"{backend.DisplayName}: skipped · {problem}");
                        continue;
                    }
                    var diagnostics = new List<VomlDiagnostic>();
                    var stopwatch = Stopwatch.StartNew();
                    var result = await TextToSpeechGenerator.SynthesizeAsync(actor, backend.Id, k_SmokeText, "", diagnostics, CancellationToken.None);
                    results.Add(result != null
                        ? $"{backend.DisplayName}: OK · {stopwatch.ElapsedMilliseconds} ms · {result.Wav.Length:N0} bytes · {result.SampleRate} Hz · {result.Request.Voice}"
                        : $"{backend.DisplayName}: ERROR · {FirstError(diagnostics)}");
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(actor);
            }

            var ok = results.Count(r => r.Contains(": OK"));
            var message = $"Text to Speech smoke test: {ok}/{results.Count} OK\n  " + string.Join("\n  ", results);
            if (ok == results.Count) Debug.Log(message);
            else Debug.LogWarning(message);
            return results;
        }
    }
}
