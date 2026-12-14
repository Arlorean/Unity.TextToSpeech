using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Parses VOML, the small SSML-like markup typed into a DialogueLine, into a backend-neutral tree.
    /// Unknown tags and attributes are errors; positions are reported against the author's text.
    /// </summary>
    public static class VomlParser
    {
        const string RootTag = "voml";
        const string RootOpen = "<" + RootTag + ">";

        public static readonly string[] SayAsValues = { "characters", "cardinal", "ordinal", "date" };

        static readonly Regex k_Rate = new(@"^(x-slow|slow|medium|fast|x-fast|default|\d+(\.\d+)?%?|[+-]\d+(\.\d+)?%)$");
        static readonly Regex k_Pitch = new(@"^(x-low|low|medium|high|x-high|default|[+-]?\d+(\.\d+)?(%|st|Hz))$");
        static readonly Regex k_Volume = new(@"^(silent|x-soft|soft|medium|loud|x-loud|default|[+-]?\d+(\.\d+)?(dB|%))$");
        static readonly Regex k_SoundName = new(@"^[a-z][a-z \-]*$");
        static readonly Regex k_Whitespace = new(@"\s+");

        public static VomlDocument Parse(string markup, List<VomlDiagnostic> diagnostics)
        {
            var doc = new VomlDocument();
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var reader = XmlReader.Create(new StringReader(RootOpen + (markup ?? "") + "</" + RootTag + ">"), settings);
            var parser = new Reader(reader, diagnostics);
            try
            {
                reader.MoveToContent();   // the hidden <voml> root
                if (!reader.IsEmptyElement) parser.ReadChildren(doc);
            }
            catch (XmlException e)
            {
                var (line, col) = MapPosition(e.LineNumber, e.LinePosition);
                diagnostics.Add(VomlDiagnostic.Error(FriendlyMessage(e.Message), line, col));
            }
            return doc;
        }

        /// <summary>Maps a position in the wrapped text back to the author's text.</summary>
        static (int line, int col) MapPosition(int line, int col) =>
            line == 1 ? (1, Math.Max(1, col - RootOpen.Length)) : (line, col);

        static string FriendlyMessage(string message)
        {
            // XmlException appends " Line n, position m." – we report the position separately.
            message = Regex.Replace(message, @"\s*Line \d+, position \d+\.\s*$", "");
            message = Regex.Replace(message, @"line (\d+) position (\d+)", m =>
            {
                var (l, c) = MapPosition(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
                return $"line {l} column {c}";
            });
            message = message.Replace("the end tag of '" + RootTag + "'", "the end of the text");
            if (message.Contains("EntityName") || message.Contains("';' expected") || message.Contains("Reference to undeclared entity"))
                message += " Write '&' as '&amp;'.";
            else if (message.Contains("Name cannot begin with"))
                message += " Write '<' as '&lt;'.";
            return message;
        }

        sealed class Reader
        {
            readonly XmlReader m_Reader;
            readonly IXmlLineInfo m_LineInfo;
            readonly List<VomlDiagnostic> m_Diagnostics;

            public Reader(XmlReader reader, List<VomlDiagnostic> diagnostics)
            {
                m_Reader = reader;
                m_LineInfo = (IXmlLineInfo)reader;
                m_Diagnostics = diagnostics;
            }

            (int line, int col) Position => MapPosition(m_LineInfo.LineNumber, m_LineInfo.LinePosition);

            void Error(string message, (int line, int col) at) => m_Diagnostics.Add(VomlDiagnostic.Error(message, at.line, at.col));

            /// <summary>Reads nodes into <paramref name="container"/> until the current element's end tag.</summary>
            public void ReadChildren(VomlContainer container)
            {
                while (m_Reader.Read())
                {
                    switch (m_Reader.NodeType)
                    {
                        case XmlNodeType.EndElement:
                            return;
                        case XmlNodeType.Text:
                        case XmlNodeType.CDATA:
                        case XmlNodeType.Whitespace:
                        case XmlNodeType.SignificantWhitespace:
                            AppendText(container, m_Reader.Value);
                            break;
                        case XmlNodeType.Element:
                            ReadElement(container);
                            break;
                    }
                }
            }

            static void AppendText(VomlContainer container, string text)
            {
                text = k_Whitespace.Replace(text, " ");
                if (container.Children.Count > 0 && container.Children[^1] is VomlText last) last.Text += text;
                else container.Children.Add(new VomlText { Text = text });
            }

            readonly struct Attr
            {
                public readonly string Value;
                public readonly (int line, int col) At;
                public Attr(string value, (int, int) at) { Value = value; At = at; }
            }

            void ReadElement(VomlContainer parent)
            {
                var at = Position;
                var name = m_Reader.Name;
                var isEmpty = m_Reader.IsEmptyElement;
                var attrs = new Dictionary<string, Attr>();
                if (m_Reader.MoveToFirstAttribute())
                {
                    do attrs[m_Reader.Name] = new Attr(m_Reader.Value, Position);
                    while (m_Reader.MoveToNextAttribute());
                    m_Reader.MoveToElement();
                }

                switch (name)
                {
                    case "pause":
                    {
                        CheckAttributes(name, attrs, "len", "ms");
                        var node = new VomlPause();
                        var hasLen = attrs.TryGetValue("len", out var len);
                        var hasMs = attrs.TryGetValue("ms", out var ms);
                        if (hasLen && hasMs) Error("<pause> takes len or ms, not both.", at);
                        if (hasLen)
                        {
                            switch (len.Value)
                            {
                                case "short": node.Length = PauseLength.Short; break;
                                case "medium": node.Length = PauseLength.Medium; break;
                                case "long": node.Length = PauseLength.Long; break;
                                default: Error($"<pause len=\"{len.Value}\"> must be short, medium or long.", len.At); break;
                            }
                        }
                        if (hasMs)
                        {
                            if (int.TryParse(ms.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v > 0 && v <= 10000)
                                node.Ms = v;
                            else
                                Error($"<pause ms=\"{ms.Value}\"> must be a whole number of milliseconds from 1 to 10000.", ms.At);
                        }
                        parent.Children.Add(node);
                        RequireEmpty(name, isEmpty, at);
                        break;
                    }
                    case "sound":
                    {
                        CheckAttributes(name, attrs, "name");
                        var node = new VomlSound { Name = Required(name, attrs, "name", at)?.Trim() };
                        if (node.Name != null && !k_SoundName.IsMatch(node.Name))
                            Error($"<sound name=\"{node.Name}\"> should be a lower-case word such as sigh, laugh or gasp.", attrs["name"].At);
                        parent.Children.Add(node);
                        RequireEmpty(name, isEmpty, at);
                        break;
                    }
                    case "emph":
                    {
                        CheckAttributes(name, attrs, "level");
                        var node = new VomlEmph();
                        if (attrs.TryGetValue("level", out var level))
                        {
                            if (level.Value == "moderate") node.Level = EmphLevel.Moderate;
                            else if (level.Value == "strong") node.Level = EmphLevel.Strong;
                            else Error($"<emph level=\"{level.Value}\"> must be moderate or strong.", level.At);
                        }
                        AddContainer(parent, node, isEmpty, at, name);
                        break;
                    }
                    case "prosody":
                    {
                        CheckAttributes(name, attrs, "rate", "pitch", "volume");
                        var node = new VomlProsody
                        {
                            Rate = Optional(attrs, "rate", k_Rate, "x-slow, slow, medium, fast, x-fast or a percentage like 80%"),
                            Pitch = Optional(attrs, "pitch", k_Pitch, "x-low, low, medium, high, x-high or a change like +2st or -10%"),
                            Volume = Optional(attrs, "volume", k_Volume, "silent, x-soft, soft, medium, loud, x-loud or a change like +3dB"),
                        };
                        if (attrs.Count == 0) Error("<prosody> needs at least one of rate, pitch or volume.", at);
                        AddContainer(parent, node, isEmpty, at, name);
                        break;
                    }
                    case "style":
                    {
                        CheckAttributes(name, attrs, "name", "degree");
                        var node = new VomlStyle { Name = Required(name, attrs, "name", at)?.Trim() };
                        if (attrs.TryGetValue("degree", out var degree))
                        {
                            if (float.TryParse(degree.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0.01f && d <= 2f)
                                node.Degree = d;
                            else
                                Error($"<style degree=\"{degree.Value}\"> must be a number from 0.01 to 2.", degree.At);
                        }
                        AddContainer(parent, node, isEmpty, at, name);
                        break;
                    }
                    case "phoneme":
                    {
                        CheckAttributes(name, attrs, "ipa");
                        parent.Children.Add(new VomlPhoneme { Ipa = Required(name, attrs, "ipa", at), Text = ReadTextOnly(name, isEmpty, at) });
                        break;
                    }
                    case "sub":
                    {
                        CheckAttributes(name, attrs, "alias");
                        parent.Children.Add(new VomlSub { Alias = Required(name, attrs, "alias", at), Text = ReadTextOnly(name, isEmpty, at) });
                        break;
                    }
                    case "say-as":
                    {
                        CheckAttributes(name, attrs, "as");
                        var asValue = Required(name, attrs, "as", at);
                        if (asValue != null && Array.IndexOf(SayAsValues, asValue) < 0)
                            Error($"<say-as as=\"{asValue}\"> must be one of: {string.Join(", ", SayAsValues)}.", attrs["as"].At);
                        parent.Children.Add(new VomlSayAs { As = asValue, Text = ReadTextOnly(name, isEmpty, at) });
                        break;
                    }
                    default:
                        Error($"Unknown tag <{name}>. Known tags: pause, emph, prosody, style, sound, phoneme, sub, say-as.", at);
                        if (!isEmpty) ReadChildren(new VomlDocument());   // keep checking what's inside, then discard it
                        break;
                }
            }

            void AddContainer(VomlContainer parent, VomlContainer node, bool isEmpty, (int, int) at, string name)
            {
                parent.Children.Add(node);
                if (isEmpty) Error($"<{name}/> is empty; wrap it around the words it applies to.", at);
                else ReadChildren(node);
            }

            void CheckAttributes(string tag, Dictionary<string, Attr> attrs, params string[] allowed)
            {
                foreach (var kv in attrs)
                {
                    if (Array.IndexOf(allowed, kv.Key) < 0)
                        Error($"Unknown attribute '{kv.Key}' on <{tag}>. Allowed: {string.Join(", ", allowed)}.", kv.Value.At);
                }
            }

            string Required(string tag, Dictionary<string, Attr> attrs, string attr, (int, int) at)
            {
                if (attrs.TryGetValue(attr, out var a) && !string.IsNullOrWhiteSpace(a.Value)) return a.Value;
                Error($"<{tag}> needs a {attr} attribute.", at);
                return null;
            }

            string Optional(Dictionary<string, Attr> attrs, string attr, Regex pattern, string expected)
            {
                if (!attrs.TryGetValue(attr, out var a)) return null;
                var value = a.Value.Trim();
                if (pattern.IsMatch(value)) return value;
                Error($"{attr}=\"{a.Value}\" isn't valid; use {expected}.", a.At);
                return null;
            }

            void RequireEmpty(string tag, bool isEmpty, (int, int) at)
            {
                if (isEmpty) return;
                var inner = new VomlDocument();
                ReadChildren(inner);
                if (inner.Children.Any(c => !c.IsBlank())) Error($"<{tag}/> can't contain text or tags; write it as <{tag} .../>.", at);
            }

            string ReadTextOnly(string tag, bool isEmpty, (int, int) at)
            {
                if (isEmpty)
                {
                    Error($"<{tag}> needs the words it applies to, e.g. <{tag} ...>word</{tag}>.", at);
                    return "";
                }
                var inner = new VomlDocument();
                ReadChildren(inner);
                var sb = new StringBuilder();
                foreach (var child in inner.Children)
                {
                    if (child is VomlText t) sb.Append(t.Text);
                    else { Error($"<{tag}> can only contain plain text.", at); return ""; }
                }
                var text = sb.ToString().Trim();
                if (text.Length == 0) Error($"<{tag}> needs the words it applies to.", at);
                return text;
            }
        }
    }
}
