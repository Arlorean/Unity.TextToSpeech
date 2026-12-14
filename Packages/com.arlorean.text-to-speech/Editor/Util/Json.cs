using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Minimal JSON reader (objects → Dictionary, arrays → List, numbers → double)
    /// and an indenting writer. JsonUtility can't handle the services' polymorphic arrays.
    /// </summary>
    public static class Json
    {
        public static object Parse(string json)
        {
            var p = new Parser(json);
            p.SkipWs();
            var value = p.ReadValue();
            p.SkipWs();
            if (!p.AtEnd) throw p.Error("Unexpected trailing characters");
            return value;
        }

        /// <summary>Follows a path of object keys / array indices; returns null if any step is missing.</summary>
        public static object Get(object node, params object[] path)
        {
            foreach (var step in path)
            {
                if (step is string key && node is Dictionary<string, object> obj) node = obj.TryGetValue(key, out var v) ? v : null;
                else if (step is int i && node is List<object> list) node = i >= 0 && i < list.Count ? list[i] : null;
                else return null;
            }
            return node;
        }

        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        /// <summary>Writes Obj/Dictionary/List/string/bool/number trees as indented JSON (2 spaces, \n).</summary>
        public static string Write(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            return sb.ToString();
        }

        static void Write(StringBuilder sb, object value, int indent)
        {
            switch (value)
            {
                case null: sb.Append("null"); break;
                case string s: sb.Append(Quote(s)); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); break;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); break;
                case IEnumerable<KeyValuePair<string, object>> obj:
                {
                    var first = true;
                    sb.Append('{');
                    foreach (var kv in obj)
                    {
                        sb.Append(first ? "\n" : ",\n").Append(' ', (indent + 1) * 2).Append(Quote(kv.Key)).Append(": ");
                        Write(sb, kv.Value, indent + 1);
                        first = false;
                    }
                    if (!first) sb.Append('\n').Append(' ', indent * 2);
                    sb.Append('}');
                    break;
                }
                case System.Collections.IEnumerable list:
                {
                    var first = true;
                    sb.Append('[');
                    foreach (var item in list)
                    {
                        sb.Append(first ? "\n" : ",\n").Append(' ', (indent + 1) * 2);
                        Write(sb, item, indent + 1);
                        first = false;
                    }
                    if (!first) sb.Append('\n').Append(' ', indent * 2);
                    sb.Append(']');
                    break;
                }
                default: throw new ArgumentException($"Can't write {value.GetType()} as JSON");
            }
        }

        /// <summary>Insertion-ordered JSON object, so written requests are deterministic.</summary>
        public sealed class Obj : List<KeyValuePair<string, object>>
        {
            public void Add(string key, object value) => Add(new KeyValuePair<string, object>(key, value));
        }

        struct Parser
        {
            readonly string m_S;
            int m_I;

            public Parser(string s) { m_S = s ?? ""; m_I = 0; }
            public bool AtEnd => m_I >= m_S.Length;
            public FormatException Error(string msg) => new($"{msg} at character {m_I} of JSON");

            public void SkipWs() { while (m_I < m_S.Length && char.IsWhiteSpace(m_S[m_I])) m_I++; }

            char Peek() => m_I < m_S.Length ? m_S[m_I] : '\0';

            void Expect(char c)
            {
                if (Peek() != c) throw Error($"Expected '{c}'");
                m_I++;
            }

            public object ReadValue()
            {
                SkipWs();
                switch (Peek())
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': ReadWord("true"); return true;
                    case 'f': ReadWord("false"); return false;
                    case 'n': ReadWord("null"); return null;
                    default: return ReadNumber();
                }
            }

            void ReadWord(string w)
            {
                if (string.CompareOrdinal(m_S, m_I, w, 0, w.Length) != 0) throw Error($"Expected '{w}'");
                m_I += w.Length;
            }

            Dictionary<string, object> ReadObject()
            {
                var d = new Dictionary<string, object>();
                Expect('{'); SkipWs();
                if (Peek() == '}') { m_I++; return d; }
                while (true)
                {
                    SkipWs();
                    var key = ReadString();
                    SkipWs(); Expect(':');
                    d[key] = ReadValue();
                    SkipWs();
                    if (Peek() == ',') { m_I++; continue; }
                    Expect('}');
                    return d;
                }
            }

            List<object> ReadArray()
            {
                var l = new List<object>();
                Expect('['); SkipWs();
                if (Peek() == ']') { m_I++; return l; }
                while (true)
                {
                    l.Add(ReadValue());
                    SkipWs();
                    if (Peek() == ',') { m_I++; continue; }
                    Expect(']');
                    return l;
                }
            }

            string ReadString()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw Error("Unterminated string");
                    var c = m_S[m_I++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (AtEnd) throw Error("Unterminated escape");
                    var e = m_S[m_I++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (m_I + 4 > m_S.Length) throw Error("Bad \\u escape");
                            sb.Append((char)int.Parse(m_S.Substring(m_I, 4), NumberStyles.HexNumber));
                            m_I += 4;
                            break;
                        default: sb.Append(e); break;
                    }
                }
            }

            double ReadNumber()
            {
                var start = m_I;
                while (m_I < m_S.Length && "+-0123456789.eE".IndexOf(m_S[m_I]) >= 0) m_I++;
                if (start == m_I) throw Error("Unexpected character");
                return double.Parse(m_S.Substring(start, m_I - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }
}
