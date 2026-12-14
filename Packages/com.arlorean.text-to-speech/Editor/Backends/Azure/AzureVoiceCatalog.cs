using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Azure's voices/list, fetched once per editor session. Feeds the translator's style check
    /// and the actor inspector's voice dropdown.
    /// </summary>
    public static class AzureVoiceCatalog
    {
        public sealed class VoiceInfo
        {
            public string ShortName, Locale, LocaleName, DisplayName, LocalName, Gender, VoiceType;
            public List<string> Styles = new();
            public List<string> Roles = new();
            /// <summary>VoiceTag.VoicePersonalities, e.g. "Warm", "Confident".</summary>
            public List<string> Personalities = new();
            /// <summary>VoiceTag.TailoredScenarios, e.g. "Narration", "Chat".</summary>
            public List<string> Scenarios = new();
            public int WordsPerMinute;
        }

        static List<VoiceInfo> s_Voices;
        static Dictionary<string, VoiceInfo> s_ByName;
        static Task<List<VoiceInfo>> s_Loading;

        public static bool IsLoaded => s_Voices != null;
        public static IReadOnlyList<VoiceInfo> Voices => s_Voices;

        /// <summary>The voice's styles, or null when the list hasn't been loaded this session.</summary>
        public static IReadOnlyCollection<string> GetCachedStyles(string voiceName)
        {
            if (s_ByName == null) return null;
            return s_ByName.TryGetValue(voiceName ?? "", out var v) ? v.Styles : Array.Empty<string>();
        }

        /// <summary>The voice by ShortName, or null when unknown or not loaded.</summary>
        public static VoiceInfo Find(string voiceName) =>
            s_ByName != null && s_ByName.TryGetValue(voiceName ?? "", out var v) ? v : null;

        /// <summary>Distinct (Locale, LocaleName) pairs sorted by locale; empty when not loaded.</summary>
        public static List<(string Locale, string LocaleName)> Locales()
        {
            var result = new List<(string, string)>();
            if (s_Voices == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in s_Voices)
                if (!string.IsNullOrEmpty(v.Locale) && seen.Add(v.Locale)) result.Add((v.Locale, v.LocaleName));
            result.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
            return result;
        }

        public static Task<List<VoiceInfo>> LoadAsync(CancellationToken ct, bool forceReload = false)
        {
            if (s_Voices != null && !forceReload) return Task.FromResult(s_Voices);
            if (s_Loading == null || forceReload) s_Loading = Fetch(ct);
            return s_Loading;
        }

        /// <summary>Starts loading in the background if an Azure key is set and the list isn't loaded; failures are logged.</summary>
        public static async void EnsureLoading()
        {
            if (IsLoaded || s_Loading != null || !TtsBackendRegistry.Get(TtsBackendId.Azure).IsConfigured(out _)) return;
            try { await LoadAsync(CancellationToken.None); }
            catch (Exception e) { UnityEngine.Debug.LogWarning($"Text to Speech: couldn't load the Azure voice list. {e.Message}"); }
        }

        static async Task<List<VoiceInfo>> Fetch(CancellationToken ct)
        {
            try
            {
                var headers = new Dictionary<string, string> { { "Ocp-Apim-Subscription-Key", CredentialStore.GetKey(TtsBackendId.Azure) } };
                var response = await HttpUtil.SendAsync("GET", TextToSpeechSettings.Instance.AzureVoicesListEndpoint, null, null, headers, ct);
                if (!response.IsSuccess) throw new TtsException("Azure: " + response.ErrorMessage);
                var voices = Parse(response.Text);
                s_Voices = voices;
                s_ByName = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var v in voices) s_ByName[v.ShortName] = v;
                return voices;
            }
            finally
            {
                s_Loading = null;
            }
        }

        static void AddStrings(object node, List<string> into)
        {
            if (node is not List<object> list) return;
            foreach (var s in list)
                if (s is string str && str.Length > 0) into.Add(str);
        }

        internal static List<VoiceInfo> Parse(string json)
        {
            var result = new List<VoiceInfo>();
            if (Json.Parse(json) is not List<object> list) return result;
            foreach (var item in list)
            {
                if (Json.Get(item, "ShortName") is not string shortName) continue;
                var info = new VoiceInfo
                {
                    ShortName = shortName,
                    Locale = Json.Get(item, "Locale") as string,
                    LocaleName = Json.Get(item, "LocaleName") as string,
                    DisplayName = Json.Get(item, "DisplayName") as string,
                    LocalName = Json.Get(item, "LocalName") as string,
                    Gender = Json.Get(item, "Gender") as string,
                    VoiceType = Json.Get(item, "VoiceType") as string,
                };
                AddStrings(Json.Get(item, "StyleList"), info.Styles);
                AddStrings(Json.Get(item, "RolePlayList"), info.Roles);
                AddStrings(Json.Get(item, "VoiceTag", "VoicePersonalities"), info.Personalities);
                AddStrings(Json.Get(item, "VoiceTag", "TailoredScenarios"), info.Scenarios);
                if (Json.Get(item, "WordsPerMinute") is string wpm && int.TryParse(wpm, out var w)) info.WordsPerMinute = w;
                else if (Json.Get(item, "WordsPerMinute") is double d) info.WordsPerMinute = (int)d;
                result.Add(info);
            }
            return result;
        }
    }
}
