using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class VomlParserTests
    {
        static VomlDocument Parse(string markup, out List<VomlDiagnostic> diagnostics)
        {
            diagnostics = new List<VomlDiagnostic>();
            return VomlParser.Parse(markup, diagnostics);
        }

        static VomlDocument ParseOk(string markup)
        {
            var doc = Parse(markup, out var diagnostics);
            Assert.That(diagnostics, Is.Empty, string.Join("\n", diagnostics));
            return doc;
        }

        static VomlDiagnostic SingleError(string markup)
        {
            Parse(markup, out var diagnostics);
            var errors = diagnostics.Where(d => d.Level == DiagnosticLevel.Error).ToList();
            Assert.That(errors, Has.Count.EqualTo(1), string.Join("\n", diagnostics));
            return errors[0];
        }

        [Test]
        public void PlainText_IsOneTextNode()
        {
            var doc = ParseOk("Hello there.");
            Assert.That(doc.Children, Has.Count.EqualTo(1));
            Assert.That(((VomlText)doc.Children[0]).Text, Is.EqualTo("Hello there."));
        }

        [Test]
        public void EmptyMarkup_IsEmptyDocument()
        {
            Assert.That(ParseOk("").Children, Is.Empty);
            Assert.That(ParseOk(null).Children, Is.Empty);
        }

        [Test]
        public void Whitespace_IsCollapsed()
        {
            var doc = ParseOk("Hello\n   there\t friend");
            Assert.That(((VomlText)doc.Children[0]).Text, Is.EqualTo("Hello there friend"));
        }

        [Test]
        public void Entities_AreDecoded()
        {
            var doc = ParseOk("Tom &amp; Jerry &lt;3 &quot;hi&quot;");
            Assert.That(((VomlText)doc.Children[0]).Text, Is.EqualTo("Tom & Jerry <3 \"hi\""));
        }

        [TestCase("<pause len=\"short\"/>", PauseLength.Short, null)]
        [TestCase("<pause len=\"medium\"/>", PauseLength.Medium, null)]
        [TestCase("<pause len=\"long\"/>", PauseLength.Long, null)]
        [TestCase("<pause/>", PauseLength.Medium, null)]
        [TestCase("<pause ms=\"700\"/>", PauseLength.Medium, 700)]
        public void Pause(string markup, PauseLength length, int? ms)
        {
            var pause = (VomlPause)ParseOk(markup).Children.Single();
            Assert.That(pause.Length, Is.EqualTo(length));
            Assert.That(pause.Ms, Is.EqualTo(ms));
        }

        [TestCase("<pause len=\"short\" ms=\"100\"/>")]
        [TestCase("<pause ms=\"-5\"/>")]
        [TestCase("<pause ms=\"lots\"/>")]
        [TestCase("<pause len=\"tiny\"/>")]
        [TestCase("<pause>text</pause>")]
        public void Pause_Invalid(string markup) => SingleError(markup);

        [Test]
        public void Emph_DefaultsToModerate_AndReadsStrong()
        {
            var doc = ParseOk("<emph>a</emph><emph level=\"strong\">b</emph>");
            Assert.That(((VomlEmph)doc.Children[0]).Level, Is.EqualTo(EmphLevel.Moderate));
            Assert.That(((VomlEmph)doc.Children[1]).Level, Is.EqualTo(EmphLevel.Strong));
            Assert.That(((VomlText)((VomlEmph)doc.Children[1]).Children[0]).Text, Is.EqualTo("b"));
        }

        [Test]
        public void Prosody_ReadsAttributes()
        {
            var p = (VomlProsody)ParseOk("<prosody rate=\"slow\" pitch=\"+2st\" volume=\"-3dB\">x</prosody>").Children[0];
            Assert.That((p.Rate, p.Pitch, p.Volume), Is.EqualTo(("slow", "+2st", "-3dB")));
        }

        [TestCase("<prosody>x</prosody>")]
        [TestCase("<prosody rate=\"glacial\">x</prosody>")]
        [TestCase("<prosody pitch=\"up\">x</prosody>")]
        [TestCase("<prosody volume=\"11\">x</prosody>")]
        public void Prosody_Invalid(string markup) => SingleError(markup);

        [Test]
        public void Style_ReadsNameAndDegree()
        {
            var s = (VomlStyle)ParseOk("<style name=\"whispering urgently\" degree=\"1.5\">x</style>").Children[0];
            Assert.That(s.Name, Is.EqualTo("whispering urgently"));
            Assert.That(s.Degree, Is.EqualTo(1.5f));
        }

        [TestCase("<style>x</style>")]
        [TestCase("<style name=\"sad\" degree=\"3\">x</style>")]
        [TestCase("<style name=\"sad\"/>")]
        public void Style_Invalid(string markup) => SingleError(markup);

        [Test]
        public void Sound()
        {
            Assert.That(((VomlSound)ParseOk("<sound name=\"gasp\"/>").Children[0]).Name, Is.EqualTo("gasp"));
            SingleError("<sound/>");
            SingleError("<sound name=\"Gasp!\"/>");
        }

        [Test]
        public void Phoneme_Sub_SayAs()
        {
            var doc = ParseOk("<phoneme ipa=\"ˈvæl.ɪ.ɡɑːr\">Valigar</phoneme><sub alias=\"World Wide Web\">WWW</sub><say-as as=\"characters\">AI</say-as>");
            var ph = (VomlPhoneme)doc.Children[0];
            var sub = (VomlSub)doc.Children[1];
            var sa = (VomlSayAs)doc.Children[2];
            Assert.That((ph.Ipa, ph.Text), Is.EqualTo(("ˈvæl.ɪ.ɡɑːr", "Valigar")));
            Assert.That((sub.Alias, sub.Text), Is.EqualTo(("World Wide Web", "WWW")));
            Assert.That((sa.As, sa.Text), Is.EqualTo(("characters", "AI")));
        }

        [TestCase("<phoneme ipa=\"x\"/>")]
        [TestCase("<phoneme>word</phoneme>")]
        [TestCase("<phoneme ipa=\"x\"><emph>word</emph></phoneme>")]
        [TestCase("<sub>x</sub>")]
        [TestCase("<say-as as=\"telephone\">123</say-as>")]
        public void TextOnlyTags_Invalid(string markup) => SingleError(markup);

        [Test]
        public void Nesting_BuildsTree()
        {
            var doc = ParseOk("<style name=\"angry\">I said <emph><prosody rate=\"slow\">no</prosody></emph>!</style>");
            var style = (VomlStyle)doc.Children.Single();
            Assert.That(style.Children, Has.Count.EqualTo(3));
            var emph = (VomlEmph)style.Children[1];
            var prosody = (VomlProsody)emph.Children.Single();
            Assert.That(((VomlText)prosody.Children.Single()).Text, Is.EqualTo("no"));
            Assert.That(((VomlText)style.Children[2]).Text, Is.EqualTo("!"));
        }

        [Test]
        public void UnknownTag_IsErrorWithPosition()
        {
            var e = SingleError("Hi <foo/>");
            StringAssert.Contains("Unknown tag <foo>", e.Message);
            Assert.That((e.Line, e.Column), Is.EqualTo((1, 5)));
        }

        [Test]
        public void UnknownTag_ContentIsStillChecked()
        {
            Parse("<foo><bar/></foo>", out var diagnostics);
            Assert.That(diagnostics.Count(d => d.Level == DiagnosticLevel.Error), Is.EqualTo(2));
        }

        [Test]
        public void UnknownAttribute_IsError()
        {
            var e = SingleError("<emph lvl=\"strong\">x</emph>");
            StringAssert.Contains("Unknown attribute 'lvl'", e.Message);
        }

        [Test]
        public void HiddenRoot_CannotBeTyped()
        {
            StringAssert.Contains("Unknown tag <voml>", SingleError("<voml>x</voml>").Message);
        }

        [Test]
        public void UnescapedAmpersand_IsErrorWithHint()
        {
            var e = SingleError("Tom & Jerry");
            StringAssert.Contains("&amp;", e.Message);
            Assert.That(e.Line, Is.EqualTo(1));
        }

        [Test]
        public void UnescapedLessThan_IsErrorWithHint()
        {
            StringAssert.Contains("&lt;", SingleError("5 < 6").Message);
        }

        [Test]
        public void UnclosedTag_IsError()
        {
            var e = SingleError("<emph>never");
            StringAssert.DoesNotContain("voml", e.Message);
        }

        [Test]
        public void MismatchedTags_ReportLineOnSecondLine()
        {
            var e = SingleError("First line.\nSecond <emph>line</prosody>.");
            Assert.That(e.Line, Is.EqualTo(2));
        }

        [Test]
        public void Comments_AreIgnored()
        {
            var doc = ParseOk("<!-- note -->Hello");
            Assert.That(((VomlText)doc.Children.Single()).Text, Is.EqualTo("Hello"));
        }
    }
}
