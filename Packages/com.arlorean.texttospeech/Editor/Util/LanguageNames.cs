using System;
using System.Collections.Generic;
using System.Globalization;

namespace TextToSpeech.Editor
{
    /// <summary>Readable labels for BCP-47 language codes, e.g. "en-GB · English (United Kingdom)".</summary>
    public static class LanguageNames
    {
        /// <summary>Codes .NET doesn't know (CultureInfo throws for yue-HK and cmn-CN in Unity's runtime).</summary>
        static readonly Dictionary<string, string> k_Known = new(StringComparer.OrdinalIgnoreCase)
        {
            { "yue-HK", "Cantonese (Hong Kong)" },
            { "cmn-CN", "Mandarin Chinese (China)" },
            { "ar-XA", "Arabic" },
        };

        static readonly Dictionary<string, string> s_Cache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>"{code} · {name}", or the bare code when no name is known.</summary>
        public static string Label(string code)
        {
            if (string.IsNullOrEmpty(code)) return code ?? "";
            var name = Name(code);
            return string.IsNullOrEmpty(name) ? code : $"{code} · {name}";
        }

        /// <summary>The language's readable name, or null. Azure's LocaleName first, then .NET, then a small built-in map.</summary>
        public static string Name(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            if (k_Known.TryGetValue(code, out var known)) return known;

            if (AzureVoiceCatalog.IsLoaded)
                foreach (var v in AzureVoiceCatalog.Voices)
                    if (string.Equals(v.Locale, code, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(v.LocaleName))
                        return v.LocaleName;

            if (s_Cache.TryGetValue(code, out var cached)) return cached;
            string name = null;
            try
            {
                var culture = CultureInfo.GetCultureInfo(code);
                // Unknown-but-accepted codes come back with the code itself (or "Unknown …") as the name.
                if (!string.IsNullOrEmpty(culture.DisplayName) && !string.Equals(culture.DisplayName, code, StringComparison.OrdinalIgnoreCase)
                    && !culture.DisplayName.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase))
                    name = culture.DisplayName;
            }
            catch (CultureNotFoundException) { }
            catch (ArgumentException) { }
            s_Cache[code] = name;
            return name;
        }
    }
}
