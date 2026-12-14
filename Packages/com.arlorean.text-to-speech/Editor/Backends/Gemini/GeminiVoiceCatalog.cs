using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Gemini's Extended Voice Library (GET /v1beta/voices, about 2,100 voices over 3 pages), cached on disk in
    /// Library/TextToSpeech for 7 days. Until it loads, <see cref="Voices"/> is the 30 classic prebuilt voices.
    /// </summary>
    public static class GeminiVoiceCatalog
    {
        public sealed class VoiceInfo
        {
            /// <summary>What goes in GeminiVoiceProfile.voice, e.g. "en-us-sami" or "kore". Unique; display names aren't.</summary>
            public string Id;
            public string DisplayName, LanguageCode, RegionCode, Accent, Description;
            /// <summary>Lower case: "female", "male" or "neutral".</summary>
            public string Gender;
            /// <summary>Lower case: "low", "medium" or "high" (null for the offline classics).</summary>
            public string Pitch;
            /// <summary>The raw persona, e.g. "High-Trust Advisor / Authoritative Advisor (Lawyer)".</summary>
            public string Persona;
            /// <summary>AI Studio's "Style": the persona's top-level group, e.g. "High-Trust Advisor".</summary>
            public string PersonaGroup;
            /// <summary>The persona's final parenthesised part, e.g. "Lawyer", or null.</summary>
            public string Role;
            /// <summary>AI Studio's "Use case": the context split on " | ".</summary>
            public List<string> UseCases = new();
        }

        /// <summary>The 30 classic prebuilt voices with the docs' one-word descriptor. Chirp 3 HD uses the same names.</summary>
        internal static readonly (string Name, string Gender, string Descriptor)[] Classics =
        {
            ("Achernar", "female", "Soft"), ("Achird", "male", "Friendly"), ("Algenib", "male", "Gravelly"),
            ("Algieba", "male", "Smooth"), ("Alnilam", "male", "Firm"), ("Aoede", "female", "Breezy"),
            ("Autonoe", "female", "Bright"), ("Callirrhoe", "female", "Easy-going"), ("Charon", "male", "Informative"),
            ("Despina", "female", "Smooth"), ("Enceladus", "male", "Breathy"), ("Erinome", "female", "Clear"),
            ("Fenrir", "male", "Excitable"), ("Gacrux", "female", "Mature"), ("Iapetus", "male", "Clear"),
            ("Kore", "female", "Firm"), ("Laomedeia", "female", "Upbeat"), ("Leda", "female", "Youthful"),
            ("Orus", "male", "Firm"), ("Puck", "male", "Upbeat"), ("Pulcherrima", "female", "Forward"),
            ("Rasalgethi", "male", "Informative"), ("Sadachbia", "male", "Lively"), ("Sadaltager", "male", "Knowledgeable"),
            ("Schedar", "male", "Even"), ("Sulafat", "female", "Warm"), ("Umbriel", "male", "Easy-going"),
            ("Vindemiatrix", "female", "Gentle"), ("Zephyr", "female", "Bright"), ("Zubenelgenubi", "male", "Casual"),
        };

        /// <summary>The classic voice's descriptor ("Firm"), or null when <paramref name="name"/> isn't a classic.</summary>
        public static string ClassicDescriptor(string name)
        {
            foreach (var c in Classics)
                if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c.Descriptor;
            return null;
        }

        static readonly TimeSpan k_MaxCacheAge = TimeSpan.FromDays(7);
        internal static string CachePath = "Library/TextToSpeech/GeminiVoices.json";

        static List<VoiceInfo> s_Voices;
        static Dictionary<string, VoiceInfo> s_ById;
        static Task<List<VoiceInfo>> s_Loading;
        static List<VoiceInfo> s_Fallback;
        static Dictionary<string, VoiceInfo> s_FallbackById;

        /// <summary>True once the full library is loaded (from the API or the disk cache).</summary>
        public static bool IsLoaded => s_Voices != null;

        /// <summary>When the loaded library was fetched from the API, or null when not loaded.</summary>
        public static DateTime? FetchedUtc { get; private set; }

        /// <summary>The full library when loaded, else the 30 classic voices (no language, pitch or persona).</summary>
        public static IReadOnlyList<VoiceInfo> Voices
        {
            get
            {
                if (s_Voices != null) return s_Voices;
                BuildFallback();
                return s_Fallback;
            }
        }

        /// <summary>The voice by id, ignoring case (so a stored "Kore" finds "kore"); null when unknown.</summary>
        public static VoiceInfo Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (s_ById != null) return s_ById.TryGetValue(id, out var v) ? v : null;
            BuildFallback();
            return s_FallbackById.TryGetValue(id, out var c) ? c : null;
        }

        /// <summary>Distinct language codes, sorted ordinally.</summary>
        public static List<string> Languages() => Distinct(Voices, v => v.LanguageCode);

        /// <summary>Distinct non-empty values of <paramref name="selector"/>, sorted.</summary>
        public static List<string> Distinct(IEnumerable<VoiceInfo> voices, Func<VoiceInfo, string> selector) =>
            voices.Select(selector).Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.Ordinal).ToList();

        /// <summary>Distinct non-empty values across a multi-valued facet (e.g. use cases), sorted.</summary>
        public static List<string> DistinctMany(IEnumerable<VoiceInfo> voices, Func<VoiceInfo, IEnumerable<string>> selector) =>
            voices.SelectMany(selector).Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.Ordinal).ToList();

        public static Task<List<VoiceInfo>> LoadAsync(CancellationToken ct, bool forceReload = false)
        {
            if (s_Voices != null && !forceReload) return Task.FromResult(s_Voices);
            if (s_Loading == null || forceReload) s_Loading = Fetch(ct, forceReload);
            return s_Loading;
        }

        /// <summary>Starts loading in the background if a Gemini key is set and the library isn't loaded; failures are logged.</summary>
        public static async void EnsureLoading()
        {
            if (IsLoaded || s_Loading != null || !TtsBackendRegistry.Get(TtsBackendId.Gemini).IsConfigured(out _)) return;
            try { await LoadAsync(CancellationToken.None); }
            catch (Exception e) { UnityEngine.Debug.LogWarning($"Text to Speech: couldn't load the Gemini voice library. {e.Message}"); }
        }

        static async Task<List<VoiceInfo>> Fetch(CancellationToken ct, bool forceReload)
        {
            try
            {
                if (!forceReload && TryReadCache(out var cached, out var fetched))
                {
                    SetVoices(cached, fetched);
                    return cached;
                }

                var headers = new Dictionary<string, string> { { "x-goog-api-key", CredentialStore.GetKey(TtsBackendId.Gemini) } };
                var endpoint = TextToSpeechSettings.Instance.geminiVoicesEndpoint;
                var records = new List<object>();
                string token = null;
                do
                {
                    var url = endpoint + "?page_size=1000" + (token == null ? "" : "&page_token=" + Uri.EscapeDataString(token));
                    var response = await HttpUtil.SendAsync("GET", url, null, null, headers, ct);
                    if (!response.IsSuccess) throw new TtsException("Gemini voices: " + response.ErrorMessage);
                    records.AddRange(ReadPage(response.Text, out token));
                } while (!string.IsNullOrEmpty(token));

                var now = DateTime.UtcNow;
                WriteCache(records, now);
                var voices = ParseRecords(records);
                SetVoices(voices, now);
                return voices;
            }
            finally
            {
                s_Loading = null;
            }
        }

        static void SetVoices(List<VoiceInfo> voices, DateTime fetchedUtc)
        {
            var byId = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in voices) byId[v.Id] = v;
            s_ById = byId;
            s_Voices = voices;
            FetchedUtc = fetchedUtc;
        }

        static bool TryReadCache(out List<VoiceInfo> voices, out DateTime fetchedUtc)
        {
            voices = null;
            fetchedUtc = default;
            try
            {
                if (!File.Exists(CachePath)) return false;
                var root = Json.Parse(File.ReadAllText(CachePath));
                if (Json.Get(root, "fetched") is not string stamp
                    || !DateTime.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out fetchedUtc)) return false;
                fetchedUtc = fetchedUtc.ToUniversalTime();
                if (DateTime.UtcNow - fetchedUtc > k_MaxCacheAge) return false;
                if (Json.Get(root, "voices") is not List<object> records) return false;
                voices = ParseRecords(records);
                return voices.Count > 0;
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
            {
                return false;   // a missing or corrupt cache just means a refetch
            }
        }

        static void WriteCache(List<object> records, DateTime fetchedUtc)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                var root = new Json.Obj
                {
                    { "fetched", fetchedUtc.ToString("o", CultureInfo.InvariantCulture) },
                    { "voices", records },
                };
                File.WriteAllText(CachePath, Json.Write(root));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning($"Text to Speech: couldn't cache the Gemini voice library in {CachePath}. {e.Message}");
            }
        }

        /// <summary>One /v1beta/voices page: the parsed voices and the next page token (null on the last page).</summary>
        internal static List<VoiceInfo> ParsePage(string json, out string nextToken) => ParseRecords(ReadPage(json, out nextToken));

        static List<object> ReadPage(string json, out string nextToken)
        {
            var root = Json.Parse(json);
            nextToken = Json.Get(root, "next_page_token") as string;
            if (string.IsNullOrEmpty(nextToken)) nextToken = null;
            return Json.Get(root, "voices") as List<object> ?? new List<object>();
        }

        static List<VoiceInfo> ParseRecords(List<object> records)
        {
            var result = new List<VoiceInfo>(records.Count);
            foreach (var record in records)
            {
                var v = ParseVoice(record);
                if (v != null) result.Add(v);
            }
            return result;
        }

        /// <summary>One raw API voice record, normalised (see <see cref="VoiceInfo"/>); null when it has no id.</summary>
        internal static VoiceInfo ParseVoice(object record)
        {
            if (Json.Get(record, "id") is not string id || id.Length == 0) return null;
            var persona = Json.Get(record, "persona") as string;
            var info = new VoiceInfo
            {
                Id = id,
                DisplayName = Json.Get(record, "display_name") as string ?? id,
                LanguageCode = Json.Get(record, "language_code") as string,
                RegionCode = Json.Get(record, "region_code") as string,
                Accent = Json.Get(record, "accent") as string,
                Gender = (Json.Get(record, "gender") as string)?.ToLowerInvariant(),
                Pitch = (Json.Get(record, "pitch") as string)?.ToLowerInvariant(),
                Persona = persona,
                PersonaGroup = PersonaGroupOf(persona),
                Role = RoleOf(persona),
                Description = Json.Get(record, "description") as string,
            };
            if (Json.Get(record, "context") is string context)
                foreach (var part in context.Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var useCase = NormaliseUseCase(part.Trim());
                    if (useCase.Length > 0 && !info.UseCases.Contains(useCase)) info.UseCases.Add(useCase);
                }
            return info;
        }

        /// <summary>"High-Trust Advisor / Authoritative Advisor (Lawyer)" → "High-Trust Advisor"; "Podcaster" joins "News &amp; Podcast Host".</summary>
        internal static string PersonaGroupOf(string persona)
        {
            if (string.IsNullOrWhiteSpace(persona)) return null;
            var group = persona;
            var slash = group.IndexOf(" / ", StringComparison.Ordinal);
            if (slash >= 0) group = group.Substring(0, slash);
            var paren = group.IndexOf(" (", StringComparison.Ordinal);
            if (paren >= 0) group = group.Substring(0, paren);
            group = group.Trim();
            return group == "Podcaster" ? "News & Podcast Host" : group;
        }

        /// <summary>The text in the persona's final parentheses ("Lawyer"), or null.</summary>
        internal static string RoleOf(string persona)
        {
            if (string.IsNullOrWhiteSpace(persona)) return null;
            var p = persona.TrimEnd();
            if (!p.EndsWith(")")) return null;
            var open = p.LastIndexOf('(');
            if (open < 0) return null;
            var role = p.Substring(open + 1, p.Length - open - 2).Trim();
            return role.Length > 0 ? role : null;
        }

        static string NormaliseUseCase(string useCase) => useCase == "Conversational" ? "Conversational / Edu" : useCase;

        static void BuildFallback()
        {
            if (s_Fallback != null) return;
            var list = new List<VoiceInfo>();
            var byId = new Dictionary<string, VoiceInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Classics)
            {
                var v = new VoiceInfo { Id = c.Name.ToLowerInvariant(), DisplayName = c.Name, Gender = c.Gender, Description = c.Descriptor };
                list.Add(v);
                byId[v.Id] = v;
            }
            s_FallbackById = byId;
            s_Fallback = list;
        }
    }
}
