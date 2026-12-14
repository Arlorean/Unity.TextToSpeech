using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TextToSpeech.Editor
{
    static class TranslatorUtil
    {
        static readonly Regex k_Spaces = new(@"\s+");
        static readonly Regex k_SpaceBeforePunctuation = new(@" (?=[.,!?;:])");

        /// <summary>Collapses whitespace runs and drops spaces left before punctuation (e.g. by a removed tag).</summary>
        public static string CollapseSpaces(string s) =>
            k_SpaceBeforePunctuation.Replace(k_Spaces.Replace(s, " "), "").Trim();

        public static string XmlEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        public static string Number(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>Adds a warning only the first time <paramref name="key"/> is seen.</summary>
        public static void WarnOnce(List<VomlDiagnostic> diagnostics, HashSet<string> seen, string key, string message)
        {
            if (seen.Add(key)) diagnostics.Add(VomlDiagnostic.Warning(message));
        }

        public static IEnumerable<VomlNode> Descendants(VomlContainer container)
        {
            foreach (var child in container.Children)
            {
                yield return child;
                if (child is VomlContainer c)
                    foreach (var d in Descendants(c)) yield return d;
            }
        }
    }
}
