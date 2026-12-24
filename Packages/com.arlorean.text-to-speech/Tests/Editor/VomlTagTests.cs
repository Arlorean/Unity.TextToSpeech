using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    /// <summary>The tags the markup field's menu offers, and where they land in the text.</summary>
    public class VomlTagTests
    {
        static VomlTag Tag(string label) => VomlTag.Common.Single(t => t.Label == label);

        [Test]
        public void EveryTag_IsOneTheParserKnows_AndSaysWhatItDoes([ValueSource(typeof(VomlTag), nameof(VomlTag.Common))] VomlTag tag)
        {
            var diagnostics = new List<VomlDiagnostic>();
            VomlParser.Parse(tag.InsertInto("Say something", 4, 13).Text, diagnostics);

            Assert.That(diagnostics.Select(d => d.Message), Is.Empty);
            Assert.That(tag.Tooltip, Is.Not.Empty);
        }

        [Test]
        public void ATagThatStandsAlone_GoesInAtTheCaret_AndLeavesTheCaretAfterIt()
        {
            var (text, from, to) = Tag("<pause/>").InsertInto("Oh no. Lasers!", 7, 7);

            Assert.That(text, Is.EqualTo("Oh no. <pause/>Lasers!"));
            Assert.That((from, to), Is.EqualTo((15, 15)));
        }

        [Test]
        public void ATagThatStandsAlone_ReplacesTheSelection_WhicheverEndTheCaretIsAt([Values] bool backwards)
        {
            var inserted = backwards
                ? Tag("<pause/>").InsertInto("Oh no (pause) Lasers!", 13, 6)
                : Tag("<pause/>").InsertInto("Oh no (pause) Lasers!", 6, 13);

            Assert.That(inserted.Text, Is.EqualTo("Oh no <pause/> Lasers!"));
        }

        [Test]
        public void ATagAroundWords_KeepsTheSelectedWordsInsideIt_StillSelected()
        {
            var (text, from, to) = Tag("<emph>…</emph>").InsertInto("I said never again", 7, 12);

            Assert.That(text, Is.EqualTo("I said <emph>never</emph> again"));
            Assert.That(text.Substring(from, to - from), Is.EqualTo("never"));
        }

        [Test]
        public void ATagAroundWords_WithNothingSelected_SelectsWordsToTypeOver()
        {
            var (text, from, to) = Tag("<emph>…</emph>").InsertInto("", 0, 0);

            Assert.That(text, Is.EqualTo("<emph>words</emph>"));
            Assert.That(text.Substring(from, to - from), Is.EqualTo(VomlTag.Placeholder));
        }

        [Test]
        public void Capitals_ChangeTheSelectedWordsThemselves()
        {
            var (text, from, to) = Tag("CAPITALS").InsertInto("I said never again", 7, 12);

            Assert.That(text, Is.EqualTo("I said NEVER again"));
            Assert.That((from, to), Is.EqualTo((7, 12)));
        }

        [Test]
        public void AnEllipsis_GoesInWithoutItsMeaning()
        {
            Assert.That(Tag("...   hesitate").InsertInto("Oh no", 5, 5).Text, Is.EqualTo("Oh no..."));
        }

        [Test]
        public void ASelectionPastTheEndOfTheText_IsKeptInsideIt()
        {
            Assert.That(Tag("<pause/>").InsertInto("Oh", 9, 12).Text, Is.EqualTo("Oh<pause/>"));
        }
    }
}
