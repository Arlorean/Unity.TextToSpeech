using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Writes each generated WAV to {outputDirectory}/{model}/{voice}/{markup}.wav under a Unity-style unique name
    /// ("…", "… (1)", …) and imports it. Never deletes or overwrites. The name is only the start of the markup: the
    /// whole markup is embedded in the file, and <see cref="ClipLibrary"/> finds clips by that.
    /// </summary>
    public static class ClipStore
    {
        /// <summary>How much of the markup a new clip's file name keeps, cut at a word with "…".</summary>
        public const int TakeFileNameLength = 48;

        /// <summary>The longest markup file name: NTFS allows 255 characters, less room for " (999).wav.meta".</summary>
        public const int MaxMarkupFileNameLength = 255 - k_TakeSuffixLength;

        /// <summary>The longest full path Windows (and Unity on it) handles without long-path support: MAX_PATH minus the terminator.</summary>
        const int k_MaxFullPath = 259;

        /// <summary>Room kept after the name for a take number and the importer's .meta: " (999).wav.meta".</summary>
        const int k_TakeSuffixLength = 15;

        /// <summary>A file name is never cut shorter than this, even in a deeply nested output directory.</summary>
        const int k_MinMarkupFileNameLength = 32;

        /// <summary>Characters Windows forbids in file names, swapped for look-alikes so the markup stays readable.</summary>
        static readonly (char From, string To)[] k_LookAlikes =
        {
            ('<', "‹"), ('>', "›"), ('"', "'"), ('/', "∕"), ('\\', "⧵"), (':', "꞉"), ('|', "ǀ"), ('?', "？"), ('*', "∗"),
        };

        /// <summary>The model's folder: the Gemini model id, "chirp3-hd" or "azure-neural".</summary>
        public static string ModelFolder(TtsBackendId backend, string model) => backend switch
        {
            TtsBackendId.Gemini => SanitizeFileName(string.IsNullOrWhiteSpace(model) ? "gemini" : model),
            TtsBackendId.ChirpHD => "chirp3-hd",
            _ => "azure-neural",
        };

        /// <summary>The voice's folder: its unique name in that model (Gemini ids are lower-case: "kore", "en-us-sami").</summary>
        public static string VoiceFolder(TtsBackendId backend, string voice)
        {
            if (string.IsNullOrWhiteSpace(voice)) return "voice";
            return SanitizeFileName(backend == TtsBackendId.Gemini ? voice.Trim().ToLowerInvariant() : voice.Trim());
        }

        /// <summary>
        /// The markup as a file name, tags included: whitespace collapsed, forbidden characters swapped for
        /// look-alikes (&lt;pause len="short"/&gt; → ‹pause len='short'∕›), cut at a word with "…" past
        /// <paramref name="maxLength"/> characters.
        /// </summary>
        public static string MarkupFileName(string markup, int maxLength = MaxMarkupFileNameLength)
        {
            var sb = new System.Text.StringBuilder();
            var space = false;
            foreach (var c in markup ?? "")
            {
                if (char.IsWhiteSpace(c) || char.IsControl(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                var swapped = false;
                foreach (var (from, to) in k_LookAlikes)
                    if (c == from) { sb.Append(to); swapped = true; break; }
                if (!swapped) sb.Append(c);
            }

            var name = sb.ToString();
            if (name.Length > maxLength)
            {
                var cut = name.LastIndexOf(' ', maxLength - 1);
                name = name.Substring(0, cut > maxLength / 2 ? cut : maxLength - 1).TrimEnd() + "…";
            }
            name = name.TrimEnd('.', ' ');   // Windows drops trailing dots and spaces
            return SanitizeFileName(name);
        }

        public static string GetUniqueName(string folder, string baseName)
        {
            var existing = Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.wav").Select(Path.GetFileNameWithoutExtension).ToArray()
                : Array.Empty<string>();
            return ObjectNames.GetUniqueName(existing, SanitizeFileName(baseName));
        }

        public static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Line";
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim();
        }

        /// <summary>Saves <paramref name="wav"/> as {outputDirectory}/{uniqueName}.wav, imports it and returns the clip.</summary>
        public static AudioClip Save(byte[] wav, string baseName, TextToSpeechSettings settings) => Save(wav, null, baseName, settings);

        /// <summary>
        /// Saves <paramref name="wav"/> as {outputDirectory}/{subfolder}/{uniqueName}.wav (subfolder may be nested,
        /// e.g. "gemini-3.8-flash-lite-tts/kore"), imports it and returns the clip.
        /// </summary>
        public static AudioClip Save(byte[] wav, string subfolder, string baseName, TextToSpeechSettings settings)
        {
            var folder = OutputFolder(settings);
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal))
                throw new InvalidOperationException($"Output directory '{folder}' must be under Assets/ so clips import as AudioClips.");
            if (!string.IsNullOrEmpty(subfolder)) folder += "/" + subfolder.Replace('\\', '/').Trim('/');
            AssetUtility.EnsureFolder(folder);
            return WriteAndImport(wav, $"{folder}/{GetUniqueName(folder, baseName)}.wav", settings);
        }

        static string OutputFolder(TextToSpeechSettings settings) => settings.outputDirectory.Replace('\\', '/').TrimEnd('/');

        /// <summary>The subfolder for a model and voice: "{model}/{voice}", e.g. "gemini-3.8-flash-lite-tts/kore".</summary>
        public static string Subfolder(TtsBackendId backend, string model, string voice) =>
            ModelFolder(backend, model) + "/" + VoiceFolder(backend, voice);

        /// <summary>
        /// Where the first clip whose markup starts this way is saved: {outputDirectory}/{model}/{voice}/{markup}.wav.
        /// Later takes (and other markup with the same start) get " (1)", " (2)", … beside it, so look clips up with
        /// <see cref="ClipLibrary.Find"/>, not by this path.
        /// </summary>
        public static string ClipPath(TextToSpeechSettings settings, TtsBackendId backend, string model, string voice, string markup)
        {
            var folder = FolderFor(settings, backend, model, voice);
            return $"{folder}/{SanitizeFileName(TakeFileName(markup, folder))}.wav";
        }

        /// <summary>The asset folder a model and voice's clips are saved in: {outputDirectory}/{model}/{voice}.</summary>
        public static string FolderFor(TextToSpeechSettings settings, TtsBackendId backend, string model, string voice) =>
            $"{OutputFolder(settings)}/{Subfolder(backend, model, voice)}";

        /// <summary>A new take's file name: the first <see cref="TakeFileNameLength"/> characters of the markup, or fewer in a deep folder.</summary>
        static string TakeFileName(string markup, string assetFolder) =>
            MarkupFileName(markup, Math.Min(TakeFileNameLength, MaxNameLength(assetFolder)));

        /// <summary>
        /// Saves a take as {outputDirectory}/{model}/{voice}/{markup}.wav (or "… (1)", …), the markup cut to
        /// <see cref="TakeFileNameLength"/> characters. The first take of a name lands on <see cref="ClipPath"/>.
        /// With <paramref name="meta"/>, captions and metadata are embedded in the file (<see cref="WavUtility.WithMetadata"/>).
        /// </summary>
        public static AudioClip SaveTake(byte[] wav, TtsBackendId backend, string model, string voice, string markup, TextToSpeechSettings settings,
            WavMetadata meta = null)
        {
            var subfolder = Subfolder(backend, model, voice);
            var name = TakeFileName(markup, $"{OutputFolder(settings)}/{subfolder}");
            if (meta != null) wav = WavUtility.WithMetadata(wav, meta);
            return Save(wav, subfolder, name, settings);
        }

        /// <summary>
        /// How long a markup file name in <paramref name="assetFolder"/> can be while the full path, take number and
        /// .meta included, stays within Windows' 259 characters.
        /// </summary>
        public static int MaxNameLength(string assetFolder)
        {
            var full = Path.GetFullPath(assetFolder).Length + 1;   // + the separator
            return Mathf.Clamp(k_MaxFullPath - full - k_TakeSuffixLength, k_MinMarkupFileNameLength, MaxMarkupFileNameLength);
        }

        static AudioClip WriteAndImport(byte[] wav, string path, TextToSpeechSettings settings)
        {
            File.WriteAllBytes(path, wav);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

            if (AssetImporter.GetAtPath(path) is AudioImporter importer)
            {
                var sample = importer.defaultSampleSettings;
                if (importer.forceToMono != settings.importForceToMono || sample.loadType != settings.importLoadType
                    || sample.compressionFormat != settings.importCompressionFormat)
                {
                    importer.forceToMono = settings.importForceToMono;
                    sample.loadType = settings.importLoadType;
                    sample.compressionFormat = settings.importCompressionFormat;
                    importer.defaultSampleSettings = sample;
                    importer.SaveAndReimport();
                }
            }

            var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
            if (clip == null) throw new InvalidOperationException($"Unity could not import {path} as an AudioClip.");
            return clip;
        }
    }
}
