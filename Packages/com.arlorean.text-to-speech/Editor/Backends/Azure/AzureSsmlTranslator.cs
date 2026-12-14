using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// VOML → Azure neural-voice SSML. Styles become mstts:express-as, but only for styles the voice
    /// supports (checked against the cached voices/list); otherwise they're dropped with a warning.
    /// </summary>
    public sealed class AzureSsmlTranslator : IMarkupTranslator
    {
        static readonly Regex k_StyleLikeName = new(@"^[A-Za-z][A-Za-z\-]*$");

        // Returns the styles a voice supports, or null if the voice list hasn't been loaded.
        readonly Func<string, IReadOnlyCollection<string>> m_StylesForVoice;

        public AzureSsmlTranslator() : this(AzureVoiceCatalog.GetCachedStyles) { }

        public AzureSsmlTranslator(Func<string, IReadOnlyCollection<string>> stylesForVoice)
        {
            m_StylesForVoice = stylesForVoice;
        }

        sealed class State
        {
            public readonly StringBuilder Sb = new();
            public readonly HashSet<string> Warned = new();
            public List<VomlDiagnostic> Diagnostics;
            public TextToSpeechSettings Settings;
            public IReadOnlyCollection<string> Styles;   // null = unknown
            public string Voice;
            public VomlStyle LineStyle;                  // a <style> already applied to the whole line
            public bool InExpressAs;
            public int InOtherElement;                   // express-as can't sit inside prosody/emphasis
        }

        public TtsRequest Translate(VomlDocument doc, TtsLineContext ctx, List<VomlDiagnostic> diagnostics)
        {
            var profile = ctx.Actor != null ? ctx.Actor.azure : new AzureVoiceProfile();
            var s = new State
            {
                Diagnostics = diagnostics,
                Settings = ctx.Settings,
                Voice = profile.voiceName,
                Styles = m_StylesForVoice?.Invoke(profile.voiceName),
            };

            // Pick one whole-line style: a <style> wrapping the line, else the Direction field
            // if it names a supported style, else the actor's default style.
            string lineStyle = null;
            var lineDegree = 1f;
            var hasStyleTags = TranslatorUtil.Descendants(doc).Any(n => n is VomlStyle);
            var direction = ctx.Direction?.Trim();

            if (doc.SoleChild() is VomlStyle whole && TryResolveStyle(whole.Name, s, out var resolved))
            {
                s.LineStyle = whole;
                lineStyle = resolved;
                lineDegree = whole.Degree;
                if (!string.IsNullOrEmpty(direction))
                    diagnostics.Add(VomlDiagnostic.Warning("Azure: the Direction field is ignored because a <style> covers the whole line."));
            }
            else if (!string.IsNullOrEmpty(direction))
            {
                if (k_StyleLikeName.IsMatch(direction) && TryResolveStyle(direction, s, out resolved))
                    lineStyle = resolved;
                else
                    diagnostics.Add(VomlDiagnostic.Warning($"Azure: Direction \"{direction}\" isn't a speaking style of {s.Voice}; it's ignored."));
            }
            if (lineStyle == null && !hasStyleTags && !string.IsNullOrWhiteSpace(profile.defaultStyle)
                && TryResolveStyle(profile.defaultStyle.Trim(), s, out resolved))
            {
                lineStyle = resolved;
                lineDegree = profile.styleDegree;
            }

            var sb = s.Sb;
            sb.Append("<speak version=\"1.0\" xmlns=\"http://www.w3.org/2001/10/synthesis\" xmlns:mstts=\"http://www.w3.org/2001/mstts\" xml:lang=\"")
              .Append(TranslatorUtil.XmlEscape(profile.languageCode)).Append("\">");
            sb.Append("<voice name=\"").Append(TranslatorUtil.XmlEscape(profile.voiceName)).Append("\">");
            var bodyStart = sb.Length;
            if (lineStyle != null)
            {
                AppendExpressAsOpen(sb, lineStyle, lineDegree);
                s.InExpressAs = true;
            }
            Walk(doc, s);
            if (lineStyle != null) sb.Append("</mstts:express-as>");
            sb.Append("</voice></speak>");

            // Trim the line's leading/trailing space inside the voice and express-as wrappers.
            var ssml = TranslatorUtil.CollapseSpaces(sb.ToString());
            ssml = Regex.Replace(ssml, @"(<voice [^>]*>|<mstts:express-as [^>]*>) ", "$1");
            ssml = Regex.Replace(ssml, @" (</mstts:express-as>|</voice>)", "$1");
            if (TranslatorUtil.CollapseSpaces(StripTags(sb.ToString(bodyStart, sb.Length - bodyStart))).Length == 0)
                diagnostics.Add(VomlDiagnostic.Error("There are no words to speak."));

            return new TtsRequest
            {
                Url = ctx.Settings.AzureEndpoint,
                ContentType = "application/ssml+xml",
                Body = ssml,
                Model = "neural",
                Voice = profile.voiceName,
            };
        }

        static string StripTags(string ssml) => Regex.Replace(ssml, "<[^>]*>", " ");

        static void AppendExpressAsOpen(StringBuilder sb, string style, float degree)
        {
            sb.Append("<mstts:express-as style=\"").Append(TranslatorUtil.XmlEscape(style)).Append('"');
            if (Math.Abs(degree - 1f) > 0.001f) sb.Append(" styledegree=\"").Append(TranslatorUtil.Number(degree)).Append('"');
            sb.Append('>');
        }

        /// <summary>Checks a style against the voice's list, returning the service's spelling.</summary>
        static bool TryResolveStyle(string name, State s, out string resolved)
        {
            resolved = name;
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (s.Styles == null)
            {
                TranslatorUtil.WarnOnce(s.Diagnostics, s.Warned, "styles-unknown",
                    $"Azure: the style list for {s.Voice} isn't loaded yet, so style \"{name}\" can't be checked. Open the Text to Speech settings and press Test connection for Azure.");
                return true;
            }
            var match = s.Styles.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
            if (match != null) { resolved = match; return true; }
            TranslatorUtil.WarnOnce(s.Diagnostics, s.Warned, "style:" + name,
                s.Styles.Count == 0
                    ? $"Azure: {s.Voice} has no speaking styles; style \"{name}\" dropped."
                    : $"Azure: {s.Voice} has no \"{name}\" style (it has: {string.Join(", ", s.Styles)}); dropped.");
            return false;
        }

        /// <summary>
        /// Azure rejects dB volumes (HTTP 400) but accepts signed percentages, so "+2dB" becomes the
        /// equivalent amplitude change "+26%". Anything else passes through.
        /// </summary>
        internal static string AzureVolume(string volume)
        {
            if (volume == null || !volume.EndsWith("dB", StringComparison.Ordinal)) return volume;
            if (!double.TryParse(volume.Substring(0, volume.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out var db))
                return volume;
            var percent = (int)Math.Round((Math.Pow(10, db / 20) - 1) * 100);
            return (percent >= 0 ? "+" : "") + percent.ToString(CultureInfo.InvariantCulture) + "%";
        }

        static void Walk(VomlContainer container, State s)
        {
            var sb = s.Sb;
            foreach (var child in container.Children)
            {
                switch (child)
                {
                    case VomlText t:
                        sb.Append(TranslatorUtil.XmlEscape(t.Text));
                        break;
                    case VomlPause p:
                        sb.Append("<break time=\"").Append(p.Ms ?? s.Settings.PauseMs(p.Length)).Append("ms\"/>");
                        break;
                    case VomlEmph e:
                        s.InOtherElement++;
                        if (s.Settings.azureEmphasisAsProsody)
                            sb.Append("<prosody volume=\"").Append(TranslatorUtil.XmlEscape(AzureVolume(s.Settings.chirpEmphasisVolume))).Append("\">");
                        else
                            sb.Append("<emphasis level=\"").Append(e.Level == EmphLevel.Strong ? "strong" : "moderate").Append("\">");
                        Walk(e, s);
                        sb.Append(s.Settings.azureEmphasisAsProsody ? "</prosody>" : "</emphasis>");
                        s.InOtherElement--;
                        break;
                    case VomlProsody pr:
                        s.InOtherElement++;
                        ChirpSsmlTranslator.AppendProsodyOpen(sb, pr, AzureVolume(pr.Volume));
                        Walk(pr, s);
                        sb.Append("</prosody>");
                        s.InOtherElement--;
                        break;
                    case VomlStyle st:
                        if (st == s.LineStyle) { Walk(st, s); break; }
                        if (s.InExpressAs || s.InOtherElement > 0)
                        {
                            TranslatorUtil.WarnOnce(s.Diagnostics, s.Warned, "nested-style:" + st.Name,
                                $"Azure: <style name=\"{st.Name}\"> can't be nested inside another style, <emph> or <prosody>; its words are kept without it.");
                            Walk(st, s);
                            break;
                        }
                        if (!TryResolveStyle(st.Name, s, out var style)) { Walk(st, s); break; }
                        AppendExpressAsOpen(sb, style, st.Degree);
                        s.InExpressAs = true;
                        Walk(st, s);
                        s.InExpressAs = false;
                        sb.Append("</mstts:express-as>");
                        break;
                    case VomlSound snd:
                        TranslatorUtil.WarnOnce(s.Diagnostics, s.Warned, "sound:" + snd.Name,
                            $"Azure: <sound name=\"{snd.Name}\"> dropped (no vocal sounds).");
                        break;
                    case VomlPhoneme ph:
                        sb.Append("<phoneme alphabet=\"ipa\" ph=\"").Append(TranslatorUtil.XmlEscape(ph.Ipa)).Append("\">")
                          .Append(TranslatorUtil.XmlEscape(ph.Text)).Append("</phoneme>");
                        break;
                    case VomlSub sub:
                        sb.Append("<sub alias=\"").Append(TranslatorUtil.XmlEscape(sub.Alias)).Append("\">")
                          .Append(TranslatorUtil.XmlEscape(sub.Text)).Append("</sub>");
                        break;
                    case VomlSayAs sa:
                        sb.Append("<say-as interpret-as=\"").Append(TranslatorUtil.XmlEscape(sa.As)).Append("\">")
                          .Append(TranslatorUtil.XmlEscape(sa.Text)).Append("</say-as>");
                        break;
                }
            }
        }
    }
}
