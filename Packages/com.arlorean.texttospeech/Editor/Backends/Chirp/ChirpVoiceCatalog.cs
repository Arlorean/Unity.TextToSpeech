using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// The Chirp 3 HD voices from Google Cloud TTS's voices list, fetched once per editor session.
    /// Until it loads, each language offers the 30 classic names as {lang}-Chirp3-HD-{Name}.
    /// </summary>
    public static class ChirpVoiceCatalog
    {
        public sealed class VoiceInfo
        {
            /// <summary>The full voice name stored in ChirpVoiceProfile.voiceName, e.g. "en-GB-Chirp3-HD-Charon".</summary>
            public string Name;
            public string LanguageCode;
            /// <summary>The part after the last '-', e.g. "Charon".</summary>
            public string ShortName;
            /// <summary>Lower case: "female" or "male" (Chirp has no neutral voices).</summary>
            public string Gender;
        }

        const string k_Marker = "-Chirp3-HD-";

        /// <summary>Chirp 3 HD's languages as listed in Nov 2026; used until the live list loads.</summary>
        static readonly string[] k_FallbackLanguages =
        {
            "ar-XA", "bg-BG", "bn-IN", "cmn-CN", "cs-CZ", "da-DK", "de-DE", "el-GR", "en-AU", "en-GB", "en-IN", "en-US",
            "es-ES", "es-US", "et-EE", "fi-FI", "fr-CA", "fr-FR", "gu-IN", "he-IL", "hi-IN", "hr-HR", "hu-HU", "id-ID",
            "it-IT", "ja-JP", "kn-IN", "ko-KR", "lt-LT", "lv-LV", "ml-IN", "mr-IN", "nb-NO", "nl-BE", "nl-NL", "pa-IN",
            "pl-PL", "pt-BR", "ro-RO", "ru-RU", "sk-SK", "sl-SI", "sr-RS", "sv-SE", "sw-KE", "ta-IN", "te-IN", "th-TH",
            "tr-TR", "uk-UA", "ur-IN", "vi-VN", "yue-HK",
        };

        static List<VoiceInfo> s_Voices;
        static Dictionary<string, VoiceInfo> s_ByName;
        static Task<List<VoiceInfo>> s_Loading;

        public static bool IsLoaded => s_Voices != null;
        public static IReadOnlyList<VoiceInfo> Voices => s_Voices;

        /// <summary>Distinct language codes (sorted); the built-in list of 53 until the live list loads.</summary>
        public static List<string> Languages() =>
            s_Voices == null
                ? k_FallbackLanguages.ToList()
                : s_Voices.Select(v => v.LanguageCode).Where(l => !string.IsNullOrEmpty(l))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.Ordinal).ToList();

        /// <summary>The voices for <paramref name="languageCode"/>: live when loaded, else the 30 classic names.</summary>
        public static List<VoiceInfo> VoicesFor(string languageCode)
        {
            languageCode ??= "";
            if (s_Voices != null)
                return s_Voices.Where(v => string.Equals(v.LanguageCode, languageCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (languageCode.Length == 0) return new List<VoiceInfo>();
            return GeminiVoiceCatalog.Classics
                .Select(c => new VoiceInfo { Name = languageCode + k_Marker + c.Name, LanguageCode = languageCode, ShortName = c.Name, Gender = c.Gender })
                .ToList();
        }

        /// <summary>The voice by full name (ignoring case), or null when unknown or not loaded.</summary>
        public static VoiceInfo Find(string name) =>
            s_ByName != null && s_ByName.TryGetValue(name ?? "", out var v) ? v : null;

        public static Task<List<VoiceInfo>> LoadAsync(CancellationToken ct, bool forceReload = false)
        {
            if (s_Voices != null && !forceReload) return Task.FromResult(s_Voices);
            if (s_Loading == null || forceReload) s_Loading = Fetch(ct);
            return s_Loading;
        }

        /// <summary>Starts loading in the background if a Google TTS key is set and the list isn't loaded; failures are logged.</summary>
        public static async void EnsureLoading()
        {
            if (IsLoaded || s_Loading != null || !TtsBackendRegistry.Get(TtsBackendId.ChirpHD).IsConfigured(out _)) return;
            try { await LoadAsync(CancellationToken.None); }
            catch (Exception e) { UnityEngine.Debug.LogWarning($"Text to Speech: couldn't load the Chirp 3 HD voice list. {e.Message}"); }
        }

        static async Task<List<VoiceInfo>> Fetch(CancellationToken ct)
        {
            try
            {
                var headers = new Dictionary<string, string> { { "x-goog-api-key", CredentialStore.GetKey(TtsBackendId.ChirpHD) } };
                var response = await HttpUtil.SendAsync("GET", TextToSpeechSettings.Instance.chirpVoicesEndpoint, null, null, headers, ct);
                if (!response.IsSuccess) throw new TtsException("Chirp 3 HD voices: " + response.ErrorMessage);
                var voices = Parse(response.Text);
                var byName = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in voices) byName[v.Name] = v;
                s_ByName = byName;
                s_Voices = voices;
                return voices;
            }
            finally
            {
                s_Loading = null;
            }
        }

        /// <summary>Parses a voices-list response, keeping only Chirp3-HD voices.</summary>
        internal static List<VoiceInfo> Parse(string json)
        {
            var result = new List<VoiceInfo>();
            if (Json.Get(Json.Parse(json), "voices") is not List<object> list) return result;
            foreach (var item in list)
            {
                if (Json.Get(item, "name") is not string name || name.IndexOf(k_Marker, StringComparison.Ordinal) < 0) continue;
                var language = Json.Get(item, "languageCodes", 0) as string ?? name.Substring(0, name.IndexOf(k_Marker, StringComparison.Ordinal));
                result.Add(new VoiceInfo
                {
                    Name = name,
                    LanguageCode = language,
                    ShortName = name.Substring(name.LastIndexOf('-') + 1),
                    Gender = (Json.Get(item, "ssmlGender") as string)?.ToLowerInvariant(),
                });
            }
            return result;
        }
    }
}
