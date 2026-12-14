using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Tools › Text to Speech › Embed Captions in Existing Clips: writes captions and metadata into every WAV a take
    /// references, from what the take already records (markup, model, voice, time), and fills the take's captions.
    /// Nothing is sent to any service. The output folder is backed up first, since the project has no version control.
    /// </summary>
    static class CaptionBackfill
    {
        /// <summary>Outside Assets/ (not imported) and not Temp/ (which Unity deletes on exit).</summary>
        internal const string BackupRoot = "TextToSpeechBackups";

        internal sealed class Summary
        {
            public int Written, AlreadyEmbedded, TakesUpdated;
            public string BackupPath;
            public readonly List<string> Failed = new();
            public readonly List<string> Shared = new();
            public readonly List<string> Unreferenced = new();

            public override string ToString()
            {
                var sb = new StringBuilder($"Text to Speech: embedded captions in {Written} clip{(Written == 1 ? "" : "s")}, " +
                                           $"{AlreadyEmbedded} already had them, {Failed.Count} failed; {TakesUpdated} take{(TakesUpdated == 1 ? "" : "s")} updated.");
                if (BackupPath != null) sb.Append($"\n  Backup of the clips before writing: {BackupPath}");
                foreach (var f in Failed) sb.Append("\n  Failed ").Append(f);
                foreach (var s in Shared) sb.Append("\n  Shared ").Append(s);
                if (Unreferenced.Count > 0)
                    sb.Append($"\n  Left alone (no take references them): {string.Join(", ", Unreferenced)}");
                return sb.ToString();
            }
        }

        [MenuItem("Tools/Text to Speech/Embed Captions in Existing Clips")]
        static void EmbedAllMenu()
        {
            var lines = AssetDatabase.FindAssets("t:" + nameof(DialogueLine))
                .Select(guid => AssetDatabase.LoadAssetAtPath<DialogueLine>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(line => line != null);
            var summary = Embed(lines, TextToSpeechSettings.Instance, BackupRoot);
            if (summary.Failed.Count > 0) Debug.LogWarning(summary.ToString());
            else Debug.Log(summary.ToString());
        }

        sealed class ClipJob
        {
            public string Path;
            public DialogueLine OwnerLine;
            public GeneratedTake OwnerTake;
            public readonly List<(DialogueLine Line, GeneratedTake Take)> Takes = new();
        }

        /// <summary>
        /// Embeds metadata in every clip the lines' takes reference. A clip shared by several lines' takes is written once,
        /// from its owner: the line whose current clip it is, else the first line by asset path. A clip whose embedded
        /// record already matches its owner take is left as it is, so running twice writes nothing the second time.
        /// </summary>
        internal static Summary Embed(IEnumerable<DialogueLine> lines, TextToSpeechSettings settings, string backupRoot)
        {
            var summary = new Summary();
            var jobs = new Dictionary<string, ClipJob>();
            foreach (var line in lines.Distinct().OrderBy(l => AssetDatabase.GetAssetPath(l), StringComparer.Ordinal))
            {
                if (line.takes == null) continue;
                foreach (var take in line.takes)
                {
                    var path = take.clip != null ? AssetDatabase.GetAssetPath(take.clip) : null;
                    if (string.IsNullOrEmpty(path) || !path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!jobs.TryGetValue(path, out var job)) jobs[path] = job = new ClipJob { Path = path };
                    job.Takes.Add((line, take));
                }
            }

            foreach (var job in jobs.Values)
            {
                var owner = job.Takes.LastOrDefault(t => t.Line.currentClip == t.Take.clip);
                if (owner.Line == null) owner = job.Takes[0];
                job.OwnerLine = owner.Line;
                job.OwnerTake = owner.Take;
                var others = job.Takes.Select(t => t.Line).Where(l => l != owner.Line).Distinct().Select(l => l.name).ToList();
                if (others.Count > 0)
                    summary.Shared.Add($"{Path.GetFileName(job.Path)}: written for {owner.Line.name}; also a take of {string.Join(", ", others)}");
            }

            // Work out what needs writing first, so the backup is only made when something will change.
            var toWrite = new List<(ClipJob Job, byte[] Bytes)>();
            var embedded = new List<(ClipJob Job, WavMetadata Meta)>();
            foreach (var job in jobs.Values.OrderBy(j => j.Path, StringComparer.Ordinal))
            {
                try
                {
                    var bytes = File.ReadAllBytes(job.Path);
                    var existing = WavUtility.TryReadMetadata(bytes);
                    if (existing != null && Matches(existing, job)) embedded.Add((job, existing));
                    else toWrite.Add((job, bytes));
                }
                catch (Exception e) { summary.Failed.Add($"{job.Path}: {e.Message}"); }
            }

            if (toWrite.Count > 0 && backupRoot != null)
                summary.BackupPath = Backup(toWrite.Select(w => w.Job.Path), backupRoot);

            var changedLines = new HashSet<DialogueLine>();
            try
            {
                for (var i = 0; i < toWrite.Count; i++)
                {
                    var (job, bytes) = toWrite[i];
                    EditorUtility.DisplayProgressBar("Text to Speech: embedding captions", Path.GetFileName(job.Path), (float)i / toWrite.Count);
                    try
                    {
                        var before = AssetDatabase.LoadAssetAtPath<AudioClip>(job.Path);
                        var samplesBefore = before != null ? before.samples : -1;
                        var meta = Build(job, bytes, settings);
                        File.WriteAllBytes(job.Path, WavUtility.WithMetadata(bytes, meta));
                        AssetDatabase.ImportAsset(job.Path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                        var after = AssetDatabase.LoadAssetAtPath<AudioClip>(job.Path);
                        if (after == null || samplesBefore >= 0 && after.samples != samplesBefore)
                            summary.Failed.Add($"{job.Path}: the clip re-imported with {(after == null ? "no clip" : after.samples + " samples")} instead of {samplesBefore}; restore it from the backup.");
                        summary.Written++;
                        embedded.Add((job, meta));
                    }
                    catch (Exception e) { summary.Failed.Add($"{job.Path}: {e.GetType().Name}: {e.Message}"); }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            summary.AlreadyEmbedded = embedded.Count - summary.Written;

            // Fill the takes: captions from the embedded record, and its cost where the take has none.
            foreach (var (job, meta) in embedded)
            {
                foreach (var (line, take) in job.Takes)
                {
                    var needsCaptions = (take.captions == null || take.captions.Count == 0) && meta.captions.Count > 0;
                    var needsCost = string.IsNullOrEmpty(take.costBasis);   // never costed (older takes have no basis)
                    if (!needsCaptions && !needsCost) continue;
                    Undo.RecordObject(line, "Embed Captions");
                    if (needsCaptions) take.captions = meta.captions.Select(c => new CaptionSegment(c.start, c.end, c.text)).ToList();
                    if (needsCost) TextToSpeechGenerator.ApplyCost(take, meta.cost);
                    EditorUtility.SetDirty(line);
                    changedLines.Add(line);
                    summary.TakesUpdated++;
                }
            }
            foreach (var line in changedLines) AssetDatabase.SaveAssetIfDirty(line);

            // Clips in the output folder that no take references (tests, samples): left alone, listed.
            var output = settings.outputDirectory.Replace('\\', '/').TrimEnd('/');
            if (Directory.Exists(output))
                foreach (var file in Directory.GetFiles(output, "*.wav", SearchOption.AllDirectories))
                {
                    var path = file.Replace('\\', '/');
                    if (!jobs.ContainsKey(path)) summary.Unreferenced.Add(path.Substring(output.Length + 1));
                }
            return summary;
        }

        /// <summary>The clip already carries this owner take's record.</summary>
        static bool Matches(WavMetadata existing, ClipJob job) =>
            existing.lineGuid == Guid(job.OwnerLine) && existing.markup == job.OwnerTake.markupSnapshot
            && existing.createdUtc == job.OwnerTake.createdUtc && existing.model == job.OwnerTake.model && existing.voice == job.OwnerTake.voice;

        static string Guid(UnityEngine.Object asset) => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));

        static WavMetadata Build(ClipJob job, byte[] wav, TextToSpeechSettings settings)
        {
            var take = job.OwnerTake;
            var line = job.OwnerLine;
            var doc = VomlParser.Parse(take.markupSnapshot ?? "", new List<VomlDiagnostic>());
            var duration = WavUtility.Duration(wav);
            var rebuilt = line.actor != null
                ? TextToSpeechGenerator.BuildRequest(line.actor, take.backend, take.markupSnapshot, take.directionSnapshot, settings, new List<VomlDiagnostic>())
                : null;
            return new WavMetadata
            {
                backend = take.backend.ToString(),
                model = take.model,
                voice = take.voice,
                actorName = line.actor != null ? line.actor.name : null,
                actorGuid = line.actor != null ? Guid(line.actor) : "",
                lineName = line.name,
                lineGuid = Guid(line),
                markup = take.markupSnapshot,
                direction = take.directionSnapshot,
                createdUtc = take.createdUtc,
                durationSec = duration,
                captions = CaptionBuilder.Build(doc, wav),
                cost = CostEstimator.Derived(take.backend, take.model, rebuilt, duration, settings),
            };
        }

        /// <summary>
        /// Copies each clip about to be rewritten (and its .meta) to {root}/{yyyyMMdd-HHmmss}/{asset path}, so restoring is
        /// copying that folder's Assets/ back over the project's. Returns the backup folder.
        /// </summary>
        static string Backup(IEnumerable<string> assetPaths, string root)
        {
            var target = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture));
            foreach (var path in assetPaths)
                foreach (var file in new[] { path, path + ".meta" })
                {
                    if (!File.Exists(file)) continue;
                    var dest = Path.Combine(target, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Copy(file, dest, overwrite: false);
                }
            return Path.GetFullPath(target).Replace('\\', '/');
        }
    }
}
