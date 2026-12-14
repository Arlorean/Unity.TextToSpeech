using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// The actor-wide Language filter, shared by all three services. A filter is "" (any language), a language
    /// ("en" = any English) or a variant ("en-GB"). The menu is two-level: "English (en)" › "United Kingdom (GB)".
    /// </summary>
    public static class LanguageOptions
    {
        /// <summary>Google's codes for variants that Gemini and Azure file under zh / ar.</summary>
        static readonly Dictionary<string, string> k_Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            { "cmn-CN", "zh-CN" },
            { "cmn-TW", "zh-TW" },
            { "yue-HK", "zh-HK" },
            { "ar-XA", "ar-001" },
        };

        static readonly Dictionary<string, string> k_LanguageNames = new(StringComparer.OrdinalIgnoreCase)
        {
            { "zh", "Chinese" },
            { "ar", "Arabic" },
            { "fil", "Filipino" },
            { "wuu", "Wu Chinese" },
            { "yue", "Cantonese" },
            { "cmn", "Mandarin Chinese" },
        };

        /// <summary>UN M.49 area codes .NET has no RegionInfo for.</summary>
        static readonly Dictionary<string, string> k_Areas = new(StringComparer.OrdinalIgnoreCase)
        {
            { "001", "World" },
            { "419", "Latin America" },
        };

        static readonly Dictionary<string, string> s_LanguageNames = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The code all three services agree on (cmn-CN → zh-CN).</summary>
        public static string Canonical(string code) =>
            code != null && k_Aliases.TryGetValue(code, out var alias) ? alias : code;

        /// <summary>"en" for "en-GB".</summary>
        public static string Primary(string code)
        {
            if (string.IsNullOrEmpty(code)) return "";
            var dash = code.IndexOf('-');
            return dash < 0 ? code : code.Substring(0, dash);
        }

        public static bool IsVariant(string filter) => !string.IsNullOrEmpty(filter) && filter.IndexOf('-') >= 0;

        /// <summary>Whether a voice in <paramref name="code"/> passes <paramref name="filter"/>.</summary>
        public static bool Matches(string code, string filter)
        {
            if (string.IsNullOrEmpty(filter)) return true;
            if (string.IsNullOrEmpty(code)) return false;
            code = Canonical(code);
            filter = Canonical(filter);
            if (IsVariant(filter)) return string.Equals(code, filter, StringComparison.OrdinalIgnoreCase);
            return string.Equals(Primary(code), filter, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Every variant any service offers, in canonical form.</summary>
        public static List<string> Codes()
        {
            var codes = new List<string>();
            codes.AddRange(GeminiVoiceCatalog.Languages());
            codes.AddRange(ChirpVoiceCatalog.Languages());
            codes.AddRange(AzureVoiceCatalog.Locales().Select(l => l.Locale));
            return codes.Where(c => !string.IsNullOrEmpty(c)).Select(Canonical)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>"Any", then a group per language holding "Any English" (when it has several variants) and its variants.</summary>
        public static List<PickerItem> Items(IEnumerable<string> codes)
        {
            var items = new List<PickerItem> { new("", "Any") };
            var byLanguage = codes.Select(Canonical).Distinct(StringComparer.OrdinalIgnoreCase)
                .GroupBy(Primary, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => GroupLabel(g.Key), StringComparer.CurrentCultureIgnoreCase);
            foreach (var language in byLanguage)
            {
                var group = new[] { GroupLabel(language.Key) };
                var variants = language.OrderBy(VariantLabel, StringComparer.CurrentCultureIgnoreCase).ToList();
                if (variants.Count > 1) items.Add(new PickerItem(language.Key, $"Any {LanguageName(language.Key)}", group, Display(language.Key)));
                items.AddRange(variants.Select(v => new PickerItem(v, VariantLabel(v), group, Display(v))));
            }
            return items;
        }

        /// <summary>The field text: "Any", "Any English" or "English › United Kingdom (GB)".</summary>
        public static string Display(string filter)
        {
            if (string.IsNullOrEmpty(filter)) return "Any";
            if (!IsVariant(filter)) return $"Any {LanguageName(filter)}";
            return $"{LanguageName(Primary(filter))} › {VariantLabel(filter)}";
        }

        /// <summary>"English (en)".</summary>
        public static string GroupLabel(string primary) => $"{LanguageName(primary)} ({primary})";

        /// <summary>"United Kingdom (GB)" for en-GB; just the subtags when no name is known.</summary>
        public static string VariantLabel(string code)
        {
            code = Canonical(code) ?? "";
            var primary = Primary(code);
            var rest = code.Length > primary.Length ? code.Substring(primary.Length + 1) : code;
            var name = VariantName(code);
            return string.IsNullOrEmpty(name) ? rest : $"{name} ({rest})";
        }

        /// <summary>
        /// Group path for a voice in <paramref name="code"/>, so a broad filter nests voices by language:
        /// any language → [language, variant]; a language → [variant]; a variant → none.
        /// </summary>
        public static string[] VoiceGroups(string code, string filter)
        {
            if (IsVariant(filter) || string.IsNullOrEmpty(code)) return Array.Empty<string>();
            return string.IsNullOrEmpty(filter)
                ? new[] { GroupLabel(Primary(Canonical(code))), VariantLabel(code) }
                : new[] { VariantLabel(code) };
        }

        /// <summary>
        /// The service's own code to move a voice to under <paramref name="filter"/>: the variant itself, or for a
        /// language its main variant (en → en-US, fr → fr-FR) if offered, else the first. Null when none match.
        /// </summary>
        public static string PickVariant(string filter, IEnumerable<string> serviceCodes)
        {
            if (string.IsNullOrEmpty(filter)) return null;
            var candidates = serviceCodes.Where(c => Matches(c, filter)).OrderBy(c => c, StringComparer.Ordinal).ToList();
            if (candidates.Count == 0) return null;
            var preferred = IsVariant(filter) ? Canonical(filter) : MainVariant(filter);
            return candidates.FirstOrDefault(c => string.Equals(Canonical(c), preferred, StringComparison.OrdinalIgnoreCase)) ?? candidates[0];
        }

        static string MainVariant(string language)
        {
            try { return CultureInfo.CreateSpecificCulture(language).Name; }
            catch (CultureNotFoundException) { return null; }
            catch (ArgumentException) { return null; }
        }

        /// <summary>"English" for "en".</summary>
        public static string LanguageName(string primary)
        {
            if (string.IsNullOrEmpty(primary)) return "";
            if (k_LanguageNames.TryGetValue(primary, out var known)) return known;
            if (s_LanguageNames.TryGetValue(primary, out var cached)) return cached;

            string name = null;
            try
            {
                var english = CultureInfo.GetCultureInfo(primary).EnglishName;
                if (!string.IsNullOrEmpty(english) && !string.Equals(english, primary, StringComparison.OrdinalIgnoreCase)
                    && !english.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase))
                    name = BeforeParen(english);
            }
            catch (CultureNotFoundException) { }
            catch (ArgumentException) { }

            // Fall back to a variant's name, e.g. "Cantonese (Hong Kong)" → "Cantonese".
            name ??= Codes().Where(c => string.Equals(Primary(c), primary, StringComparison.OrdinalIgnoreCase))
                .Select(LanguageNames.Name).Where(n => !string.IsNullOrEmpty(n)).Select(BeforeParen).FirstOrDefault();
            name ??= primary;
            s_LanguageNames[primary] = name;
            return name;
        }

        /// <summary>"United Kingdom" for en-GB (the parenthesised part of the full name), else the region's name, else null.</summary>
        static string VariantName(string code)
        {
            var parts = code.Split('-');
            if (parts.Length == 2 && k_Areas.TryGetValue(parts[1], out var area)) return area;
            var full = LanguageNames.Name(code);
            if (!string.IsNullOrEmpty(full))
            {
                var open = full.IndexOf('(');
                var close = full.LastIndexOf(')');
                if (open >= 0 && close > open) return full.Substring(open + 1, close - open - 1).Trim();
            }
            if (parts.Length >= 2 && parts[1].Length == 2)
            {
                try { return new RegionInfo(parts[1]).EnglishName; }
                catch (ArgumentException) { }
            }
            return null;
        }

        static string BeforeParen(string s)
        {
            var open = s.IndexOf(" (", StringComparison.Ordinal);
            return open > 0 ? s.Substring(0, open) : s;
        }
    }
}
