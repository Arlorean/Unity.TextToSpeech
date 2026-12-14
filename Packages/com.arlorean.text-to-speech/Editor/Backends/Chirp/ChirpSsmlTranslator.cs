using System.Collections.Generic;
using System.Text;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// VOML → Cloud Text-to-Speech request with Chirp 3 HD SSML. Only emits the elements Chirp 3 HD
    /// supports (speak, say-as, phoneme, sub, break, prosody); anything else is dropped here with a
    /// warning rather than silently ignored by the service.
    /// </summary>
    public sealed class ChirpSsmlTranslator : IMarkupTranslator
    {
        public TtsRequest Translate(VomlDocument doc, TtsLineContext ctx, List<VomlDiagnostic> diagnostics)
        {
            var profile = ctx.Actor != null ? ctx.Actor.chirp : new ChirpVoiceProfile();
            var warned = new HashSet<string>();
            var sb = new StringBuilder();
            Walk(doc, sb, ctx.Settings, diagnostics, warned);

            var inner = TranslatorUtil.CollapseSpaces(sb.ToString());
            if (inner.Length == 0) diagnostics.Add(VomlDiagnostic.Error("There are no words to speak."));
            if (!string.IsNullOrWhiteSpace(ctx.Direction))
                diagnostics.Add(VomlDiagnostic.Warning("Chirp: the Direction field has no equivalent and is ignored."));

            var body = new Json.Obj
            {
                { "input", new Json.Obj { { "ssml", "<speak>" + inner + "</speak>" } } },
                { "voice", new Json.Obj { { "languageCode", profile.languageCode }, { "name", profile.voiceName } } },
                { "audioConfig", new Json.Obj
                    {
                        { "audioEncoding", "LINEAR16" },
                        { "sampleRateHertz", 24000 },
                        { "speakingRate", profile.speakingRate },
                    }
                },
            };

            return new TtsRequest
            {
                Url = ctx.Settings.chirpEndpoint,
                ContentType = "application/json",
                Body = Json.Write(body),
                Model = "chirp3-hd",
                Voice = profile.voiceName,
            };
        }

        static void Walk(VomlContainer container, StringBuilder sb, TextToSpeechSettings settings, List<VomlDiagnostic> diagnostics, HashSet<string> warned)
        {
            foreach (var child in container.Children)
            {
                switch (child)
                {
                    case VomlText t:
                        sb.Append(TranslatorUtil.XmlEscape(t.Text));
                        break;
                    case VomlPause p:
                        sb.Append("<break time=\"").Append(p.Ms ?? settings.PauseMs(p.Length)).Append("ms\"/>");
                        break;
                    case VomlEmph e:
                        // Chirp has no <emphasis>; a volume lift is the configured stand-in.
                        sb.Append("<prosody volume=\"").Append(TranslatorUtil.XmlEscape(settings.chirpEmphasisVolume)).Append("\">");
                        Walk(e, sb, settings, diagnostics, warned);
                        sb.Append("</prosody>");
                        break;
                    case VomlProsody pr:
                        AppendProsodyOpen(sb, pr);
                        Walk(pr, sb, settings, diagnostics, warned);
                        sb.Append("</prosody>");
                        break;
                    case VomlStyle st:
                        TranslatorUtil.WarnOnce(diagnostics, warned, "style:" + st.Name,
                            $"Chirp: <style name=\"{st.Name}\"> dropped (no speaking styles); its words are kept.");
                        Walk(st, sb, settings, diagnostics, warned);
                        break;
                    case VomlSound snd:
                        TranslatorUtil.WarnOnce(diagnostics, warned, "sound:" + snd.Name,
                            $"Chirp: <sound name=\"{snd.Name}\"> dropped (no vocal sounds).");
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

        internal static void AppendProsodyOpen(StringBuilder sb, VomlProsody pr) => AppendProsodyOpen(sb, pr, pr.Volume);

        /// <param name="volume">pr.Volume, possibly rewritten for the target service.</param>
        internal static void AppendProsodyOpen(StringBuilder sb, VomlProsody pr, string volume)
        {
            sb.Append("<prosody");
            if (pr.Rate != null) sb.Append(" rate=\"").Append(TranslatorUtil.XmlEscape(pr.Rate)).Append('"');
            if (pr.Pitch != null) sb.Append(" pitch=\"").Append(TranslatorUtil.XmlEscape(pr.Pitch)).Append('"');
            if (volume != null) sb.Append(" volume=\"").Append(TranslatorUtil.XmlEscape(volume)).Append('"');
            sb.Append('>');
        }
    }
}
