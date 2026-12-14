using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class ClipLibraryTests
    {
        const string TempFolder = "Assets/TextToSpeechTestTemp";
        const string Model = "gemini-3.8-flash-lite-tts";

        TextToSpeechSettings m_Settings;

        [SetUp]
        public void SetUp()
        {
            AssetDatabase.DeleteAsset(TempFolder);
            m_Settings = ScriptableObject.CreateInstance<TextToSpeechSettings>();
            m_Settings.outputDirectory = TempFolder + "/Generated";
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(m_Settings);
            AssetDatabase.DeleteAsset(TempFolder);
        }

        static byte[] Silence() => WavUtility.EnsureWav(new byte[4800], 24000);

        string Save(string voice, string markup, string direction = "", string created = "2026-11-09T18:00:00.0000000Z",
            string lineName = "Line_01")
        {
            var meta = new WavMetadata
            {
                backend = "Gemini", model = Model, voice = voice, markup = markup, direction = direction,
                createdUtc = created, lineName = lineName,
            };
            return AssetDatabase.GetAssetPath(ClipStore.SaveTake(Silence(), TtsBackendId.Gemini, Model, voice, markup, m_Settings, meta));
        }

        const string Long = "Listen carefully, because I will only say this once: the convoy leaves at dawn ";

        [Test]
        public void Find_MatchesTheEmbeddedMarkup_NotTheShortFileName()
        {
            var a1 = Save("kore", Long + "from the north gate.");
            var a2 = Save("kore", Long + "from the north gate.", created: "2026-11-09T19:00:00.0000000Z");
            var b = Save("kore", Long + "from the south gate.");

            Assert.That(Path.GetFileNameWithoutExtension(a1), Is.EqualTo(Path.GetFileNameWithoutExtension(b).Replace(" (2)", "")),
                "the two markups share a short file name");
            var found = ClipLibrary.Find(m_Settings, TtsBackendId.Gemini, Model, "Kore", Long + "from the north gate.");
            Assert.That(found.ConvertAll(c => c.Path), Is.EqualTo(new[] { a2, a1 }), "newest first");
            Assert.That(ClipLibrary.Find(m_Settings, TtsBackendId.Gemini, Model, "kore", Long + "from the south gate.").ConvertAll(c => c.Path),
                Is.EqualTo(new[] { b }));
        }

        [Test]
        public void Find_IgnoresWhitespace_AndOnlyLooksInThatVoice()
        {
            var path = Save("kore", "Hold <pause/> position.");
            Save("puck", "Hold <pause/> position.");

            var found = ClipLibrary.Find(m_Settings, TtsBackendId.Gemini, Model, "kore", "  Hold\n<pause/>   position.\n");
            Assert.That(found.ConvertAll(c => c.Path), Is.EqualTo(new[] { path }));
            Assert.That(ClipLibrary.Find(m_Settings, TtsBackendId.Gemini, Model, "zephyr", "Hold <pause/> position."), Is.Empty);
            Assert.That(ClipLibrary.Find(m_Settings, TtsBackendId.Gemini, Model, "kore", "Hold position."), Is.Empty);
        }

        [Test]
        public void FindSample_PrefersAClipSpokenWithoutDirection()
        {
            var plain = Save("kore", "Over here.", "", "2026-11-09T18:00:00.0000000Z", SavedClip.SampleLineName);
            Save("kore", "Over here.", "whispering", "2026-11-09T19:00:00.0000000Z");

            var sample = ClipLibrary.FindSample(m_Settings, TtsBackendId.Gemini, Model, "kore", "Over here.");
            Assert.That(sample?.Path, Is.EqualTo(plain));
            Assert.That(sample?.IsSample, Is.True);
            Assert.That(ClipLibrary.FindSample(m_Settings, TtsBackendId.Gemini, Model, "kore", "Not saved."), Is.Null);
        }

        [Test]
        public void Find_MatchesAClipWithoutMetadataByItsFullLengthName()
        {
            var markup = Long + "from the east gate, and nobody is to be late.";
            var folder = ClipStore.FolderFor(m_Settings, TtsBackendId.Gemini, Model, "kore");
            var legacy = ClipStore.Save(Silence(), Model + "/kore", ClipStore.MarkupFileName(markup, ClipStore.MaxNameLength(folder)), m_Settings);

            var found = ClipLibrary.Find(m_Settings, TtsBackendId.Gemini, Model, "kore", markup);
            Assert.That(found.ConvertAll(c => c.Path), Is.EqualTo(new[] { AssetDatabase.GetAssetPath(legacy) }));
            Assert.That(found[0].Meta, Is.Null);
        }

        [Test]
        public void SavingAClip_BumpsTheVersion()
        {
            var before = ClipLibrary.Version;
            Save("kore", "Move out.");
            Assert.That(ClipLibrary.Version, Is.GreaterThan(before));
        }
    }
}
