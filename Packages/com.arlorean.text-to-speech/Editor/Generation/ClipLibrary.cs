using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace TextToSpeech.Editor
{
    /// <summary>A generated clip on disk and the metadata embedded in it (null for a clip saved before metadata existed).</summary>
    public readonly struct SavedClip
    {
        public readonly string Path;
        public readonly WavMetadata Meta;

        public SavedClip(string path, WavMetadata meta)
        {
            Path = path;
            Meta = meta;
        }

        /// <summary>True when a Voice Actor's Sample player made it rather than a Dialogue Line.</summary>
        public bool IsSample => Meta != null && Meta.lineName == SampleLineName;

        public const string SampleLineName = "(sample)";
    }

    /// <summary>
    /// Finds saved clips by what they say rather than by file name: every clip's embedded "vomd" metadata records its
    /// model, voice and full markup, so the file name can stay short. Reads are cached by path and last write time.
    /// </summary>
    public static class ClipLibrary
    {
        static readonly Dictionary<string, (DateTime WriteTime, WavMetadata Meta)> s_Cache = new();

        /// <summary>File reads so far; lets a test check the cache.</summary>
        internal static int Reads { get; private set; }

        /// <summary>Goes up whenever a .wav is imported, deleted or moved, so inspectors know to look again.</summary>
        public static int Version { get; private set; }

        internal static void Changed() => Version++;

        /// <summary>The clip's embedded metadata, cached by path and last write time; null when it has none.</summary>
        public static WavMetadata Read(string path)
        {
            if (!File.Exists(path)) return null;
            var time = File.GetLastWriteTimeUtc(path);
            if (s_Cache.TryGetValue(path, out var cached) && cached.WriteTime == time) return cached.Meta;
            WavMetadata meta = null;
            try
            {
                Reads++;
                meta = WavUtility.TryReadMetadata(File.ReadAllBytes(path));
            }
            catch (Exception e) when (e is IOException || e is FormatException || e is UnauthorizedAccessException) { }
            s_Cache[path] = (time, meta);
            return meta;
        }

        /// <summary>Markup with whitespace runs collapsed and trimmed, so a reflowed line still matches.</summary>
        public static string NormalizeMarkup(string markup)
        {
            var sb = new System.Text.StringBuilder();
            var space = false;
            foreach (var c in markup ?? "")
            {
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Every saved clip of <paramref name="markup"/> by this model and voice, newest first. Clips are matched on
        /// their embedded markup; a clip without metadata matches only under the old full-length markup file name.
        /// </summary>
        public static List<SavedClip> Find(TextToSpeechSettings settings, TtsBackendId backend, string model, string voice, string markup)
        {
            var found = new List<SavedClip>();
            var folder = ClipStore.FolderFor(settings, backend, model, voice);
            if (!Directory.Exists(folder)) return found;

            var wanted = NormalizeMarkup(markup);
            var legacyName = ClipStore.MarkupFileName(markup, ClipStore.MaxNameLength(folder));
            var modelFolder = ClipStore.ModelFolder(backend, model);
            var voiceFolder = ClipStore.VoiceFolder(backend, voice);
            foreach (var file in Directory.GetFiles(folder, "*.wav"))
            {
                var path = file.Replace('\\', '/');
                var meta = Read(path);
                if (meta != null)
                {
                    if (NormalizeMarkup(meta.markup) != wanted) continue;
                    // The folder already names the model and voice; check the record agrees in case a file was moved.
                    if (!string.IsNullOrEmpty(meta.model) && ClipStore.ModelFolder(backend, meta.model) != modelFolder) continue;
                    if (!string.IsNullOrEmpty(meta.voice) && ClipStore.VoiceFolder(backend, meta.voice) != voiceFolder) continue;
                }
                else
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    if (name != legacyName && !name.StartsWith(legacyName + " (", StringComparison.Ordinal)) continue;
                }
                found.Add(new SavedClip(path, meta));
            }
            found.Sort((a, b) => string.CompareOrdinal(Created(b), Created(a)));
            return found;
        }

        /// <summary>The newest saved clip a Sample of <paramref name="markup"/> can replay, preferring one spoken without direction.</summary>
        public static SavedClip? FindSample(TextToSpeechSettings settings, TtsBackendId backend, string model, string voice, string markup)
        {
            var clips = Find(settings, backend, model, voice, markup);
            foreach (var c in clips)
                if (c.Meta == null || string.IsNullOrEmpty(c.Meta.direction)) return c;
            return clips.Count > 0 ? clips[0] : null;
        }

        /// <summary>The ISO 8601 creation time, or the file's write time for clips without metadata.</summary>
        static string Created(SavedClip c) =>
            !string.IsNullOrEmpty(c.Meta?.createdUtc)
                ? c.Meta.createdUtc
                : File.GetLastWriteTimeUtc(c.Path).ToString("o", System.Globalization.CultureInfo.InvariantCulture);

        sealed class Watcher : AssetPostprocessor
        {
            static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
            {
                if (AnyWav(imported) || AnyWav(deleted) || AnyWav(moved)) Changed();
            }

            static bool AnyWav(string[] paths)
            {
                foreach (var p in paths)
                    if (p.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
        }
    }
}
