using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// VOML → Gemini TTS Interactions request. The text field is read out verbatim, so it carries only
    /// spoken words plus inline vocal and pause tags; acting notes go in speech_metadata.style.
    /// </summary>
    public sealed class GeminiTranslator : IMarkupTranslator
    {
        /// <summary>Vocal tags Google recommends; others are passed through with a warning.</summary>
        public static readonly HashSet<string> RecommendedSounds = new(StringComparer.Ordinal)
        {
            "sigh", "laugh", "chuckle", "giggle", "gasp", "cough", "breath", "sniff", "sob", "yawn", "groan", "scream",
        };

        /// <summary>A run of text spoken with the same partial styles; each becomes one content item.</summary>
        sealed class Segment
        {
            public readonly StringBuilder Text = new();
            public List<string> Styles;
        }

        sealed class State
        {
            public readonly List<Segment> Segments = new();
            public readonly List<string> LineStyles = new();     // whole-line <style>/<prosody>: every item
            public readonly List<string> LocalStyles = new();    // enclosing partial ones: the current item only
            public Segment Current;                              // null → the next text starts a new item
            public readonly HashSet<string> Warned = new();
            public List<VomlDiagnostic> Diagnostics;
            public int EmphDepth;

            public void Append(string text)
            {
                if (Current == null)
                {
                    Current = new Segment { Styles = LocalStyles.Distinct().ToList() };
                    Segments.Add(Current);
                }
                Current.Text.Append(text);
            }
        }

        public TtsRequest Translate(VomlDocument doc, TtsLineContext ctx, List<VomlDiagnostic> diagnostics)
        {
            var profile = ctx.Actor != null ? ctx.Actor.gemini : new GeminiVoiceProfile();
            var state = new State { Diagnostics = diagnostics };
            Walk(doc, true, state);

            // One request can carry several text items, each with its own style (verified Nov 2026),
            // so a partial <style>/<prosody> becomes its own item instead of restyling the whole line.
            var content = new List<object>();
            foreach (var segment in MergeSegments(state.Segments))
            {
                var styleParts = new List<string> { profile.baseStyle, ctx.Direction };
                styleParts.AddRange(state.LineStyles);
                styleParts.AddRange(segment.Styles);
                var style = string.Join("; ", styleParts.Where(s => !string.IsNullOrWhiteSpace(s)).Select(TranslatorUtil.CollapseSpaces));

                var item = new Json.Obj { { "type", "text" }, { "text", segment.Text } };
                if (style.Length > 0)
                    item.Add("annotations", new List<object> { new Json.Obj { { "type", "speech_metadata" }, { "style", style } } });
                content.Add(item);
            }
            if (content.Count == 0) diagnostics.Add(VomlDiagnostic.Error("There are no words to speak."));

            var body = new Json.Obj
            {
                { "model", profile.model },
                { "input", new List<object> { new Json.Obj { { "type", "user_input" }, { "content", content } } } },
                { "response_format", new Json.Obj { { "type", "audio" } } },
                { "generation_config", new Json.Obj { { "speech_config", new List<object> { new Json.Obj { { "voice", profile.voice } } } } } },
            };

            return new TtsRequest
            {
                Url = ctx.Settings.geminiEndpoint,
                ContentType = "application/json",
                Body = Json.Write(body),
                Model = profile.model,
                Voice = profile.voice,
            };
        }

        /// <summary>
        /// Joins wordless runs (punctuation, a lone pause or sound) to a neighbour so no item is just ".",
        /// then merges neighbours that ended up with the same styles.
        /// </summary>
        static List<(string Text, List<string> Styles)> MergeSegments(List<Segment> segments)
        {
            var merged = new List<(string Text, List<string> Styles)>();
            var pending = "";   // wordless text before the first item with words
            foreach (var segment in segments)
            {
                var text = segment.Text.ToString();
                if (!HasWords(text))
                {
                    if (merged.Count > 0) merged[^1] = (merged[^1].Text + text, merged[^1].Styles);
                    else pending += text;
                    continue;
                }
                text = pending + text;
                pending = "";
                if (merged.Count > 0 && merged[^1].Styles.SequenceEqual(segment.Styles))
                    merged[^1] = (merged[^1].Text + text, merged[^1].Styles);
                else
                    merged.Add((text, segment.Styles));
            }
            if (merged.Count == 0) merged.Add((pending, new List<string>()));   // e.g. a line that is only <sigh/>

            var result = new List<(string Text, List<string> Styles)>();
            foreach (var (text, styles) in merged)
            {
                var collapsed = TranslatorUtil.CollapseSpaces(text);
                if (collapsed.Length > 0) result.Add((collapsed, styles));
            }
            return result;
        }

        static readonly System.Text.RegularExpressions.Regex k_Tags = new("<[^>]*>");

        static bool HasWords(string text) => k_Tags.Replace(text, "").Any(char.IsLetterOrDigit);

        static void Walk(VomlContainer container, bool wholeLine, State s)
        {
            var sole = container.SoleChild();
            foreach (var child in container.Children)
            {
                var childWholeLine = wholeLine && child == sole;
                switch (child)
                {
                    case VomlText t:
                        var text = t.Text.Replace("<", "").Replace(">", "");   // a literal bracket could be read as a tag
                        s.Append(s.EmphDepth > 0 ? text.ToUpperInvariant() : text);
                        break;
                    case VomlPause p:
                        var isLong = p.Ms.HasValue ? p.Ms.Value >= 700 : p.Length == PauseLength.Long;
                        s.Append(isLong ? " <long pause> " : " <short pause> ");
                        break;
                    case VomlSound snd:
                        if (!RecommendedSounds.Contains(snd.Name))
                            TranslatorUtil.WarnOnce(s.Diagnostics, s.Warned, "sound:" + snd.Name,
                                $"Gemini: <{snd.Name}> isn't one of the recommended vocal tags ({string.Join(", ", RecommendedSounds)}); it may be read aloud.");
                        s.Append(" <" + snd.Name + "> ");
                        break;
                    case VomlEmph e:
                        s.EmphDepth++;
                        Walk(e, childWholeLine, s);
                        s.EmphDepth--;
                        break;
                    case VomlProsody pr:
                        WalkStyled(ProsodyWords(pr), pr, childWholeLine, s);
                        break;
                    case VomlStyle st:
                        WalkStyled(StyleWords(st), st, childWholeLine, s);
                        break;
                    case VomlPhoneme ph:
                        TranslatorUtil.WarnOnce(s.Diagnostics, s.Warned, "phoneme:" + ph.Text,
                            $"Gemini: no phonetic input; '{ph.Text}' is read as written.");
                        s.Append(Sanitize(ph.Text, s));
                        break;
                    case VomlSub sub:
                        s.Append(Sanitize(sub.Alias, s));
                        break;
                    case VomlSayAs sa:
                        s.Append(Sanitize(sa.Text, s));
                        break;
                }
            }
        }

        static string Sanitize(string text, State s)
        {
            text = (text ?? "").Replace("<", "").Replace(">", "");
            return s.EmphDepth > 0 ? text.ToUpperInvariant() : text;
        }

        /// <summary>A whole-line style applies to every item; a partial one to the items made from its contents.</summary>
        static void WalkStyled(string words, VomlContainer container, bool wholeLine, State s)
        {
            if (string.IsNullOrEmpty(words))
            {
                Walk(container, wholeLine, s);
                return;
            }
            if (wholeLine)
            {
                if (!s.LineStyles.Contains(words)) s.LineStyles.Add(words);
                Walk(container, true, s);
                return;
            }
            s.LocalStyles.Add(words);
            s.Current = null;
            Walk(container, false, s);
            s.LocalStyles.RemoveAt(s.LocalStyles.Count - 1);
            s.Current = null;
        }

        static string StyleWords(VomlStyle st)
        {
            if (string.IsNullOrWhiteSpace(st.Name)) return null;
            if (st.Degree >= 1.5f) return st.Name + " (strongly)";
            if (st.Degree <= 0.5f) return st.Name + " (slightly)";
            return st.Name;
        }

        internal static string ProsodyWords(VomlProsody pr)
        {
            var words = new List<string>();
            switch (Direction(pr.Rate, "x-slow", "slow", "fast", "x-fast", 100))
            {
                case -2: words.Add("speaking very slowly"); break;
                case -1: words.Add("speaking slowly"); break;
                case 1: words.Add("speaking quickly"); break;
                case 2: words.Add("speaking very quickly"); break;
            }
            switch (Direction(pr.Pitch, "x-low", "low", "high", "x-high", 0))
            {
                case -2: words.Add("very low pitch"); break;
                case -1: words.Add("lower pitch"); break;
                case 1: words.Add("higher pitch"); break;
                case 2: words.Add("very high pitch"); break;
            }
            if (pr.Volume == "silent") words.Add("silently");
            else
            {
                switch (Direction(pr.Volume, "x-soft", "soft", "loud", "x-loud", 0))
                {
                    case -2: words.Add("very softly"); break;
                    case -1: words.Add("softly"); break;
                    case 1: words.Add("loudly"); break;
                    case 2: words.Add("very loudly"); break;
                }
            }
            return string.Join(", ", words);
        }

        /// <summary>
        /// -2..2 for a keyword (x-low, low, high, x-high) or the sign of a relative change.
        /// Unsigned percentages (rate="80%") compare against <paramref name="neutral"/>.
        /// </summary>
        static int Direction(string value, string veryLow, string low, string high, string veryHigh, float neutral)
        {
            if (string.IsNullOrEmpty(value)) return 0;
            if (value == veryLow) return -2;
            if (value == low) return -1;
            if (value == high) return 1;
            if (value == veryHigh) return 2;
            var digits = value.TrimEnd('%', 's', 't', 'H', 'z', 'd', 'B');
            if (!float.TryParse(digits, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n)) return 0;
            var signed = value.StartsWith("+") || value.StartsWith("-");
            var delta = signed ? n : value.EndsWith("%") ? n - neutral : n - 1f;   // bare numbers are multipliers
            return delta > 0 ? 1 : delta < 0 ? -1 : 0;
        }
    }
}
