using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class ClipStoreTests
    {
        const string TempFolder = "Assets/TextToSpeechTestTemp";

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

        static byte[] Silence(int samples = 2400) => WavUtility.EnsureWav(new byte[samples * 2], 24000);

        [Test]
        public void ThreeSaves_GetUnityStyleUniqueNames()
        {
            var a = ClipStore.Save(Silence(), "Intro_01", m_Settings);
            var b = ClipStore.Save(Silence(), "Intro_01", m_Settings);
            var c = ClipStore.Save(Silence(), "Intro_01", m_Settings);

            Assert.That(new[] { a.name, b.name, c.name }, Is.EqualTo(new[] { "Intro_01", "Intro_01 (1)", "Intro_01 (2)" }));
            Assert.That(AssetDatabase.GetAssetPath(c), Is.EqualTo(TempFolder + "/Generated/Intro_01 (2).wav"));
        }

        [Test]
        public void Save_AppliesImportSettings()
        {
            var clip = ClipStore.Save(Silence(), "Line", m_Settings);
            var importer = (AudioImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip));
            Assert.That(importer.forceToMono, Is.True);
            Assert.That(importer.defaultSampleSettings.loadType, Is.EqualTo(AudioClipLoadType.DecompressOnLoad));
            Assert.That(importer.defaultSampleSettings.compressionFormat, Is.EqualTo(AudioCompressionFormat.PCM));
            Assert.That(clip.frequency, Is.EqualTo(24000));
            Assert.That(clip.length, Is.EqualTo(0.1f).Within(0.01f));
        }

        [Test]
        public void Save_RejectsFolderOutsideAssets()
        {
            m_Settings.outputDirectory = "Library/Somewhere";
            Assert.Throws<System.InvalidOperationException>(() => ClipStore.Save(Silence(), "Line", m_Settings));
        }

        [Test]
        public void UniqueName_InEmptyOrMissingFolder_IsBaseName()
        {
            Assert.That(ClipStore.GetUniqueName(TempFolder + "/Missing", "Intro_01"), Is.EqualTo("Intro_01"));
        }

        [Test]
        public void SanitizeFileName_ReplacesInvalidCharacters()
        {
            Assert.That(ClipStore.SanitizeFileName("a/b:c"), Does.Not.Contain("/").And.Not.Contain(":"));
            Assert.That(ClipStore.SanitizeFileName("  "), Is.EqualTo("Line"));
        }

        [Test]
        public void Save_InSubfolder_NestsUnderTheOutputDirectory()
        {
            var clip = ClipStore.Save(Silence(), "gemini-3.8-flash-lite-tts/kore", "Hello there", m_Settings);
            Assert.That(AssetDatabase.GetAssetPath(clip), Is.EqualTo(TempFolder + "/Generated/gemini-3.8-flash-lite-tts/kore/Hello there.wav"));
            var again = ClipStore.Save(Silence(), "gemini-3.8-flash-lite-tts/kore", "Hello there", m_Settings);
            Assert.That(again.name, Is.EqualTo("Hello there (1)"));
        }

        [Test]
        public void Folders_AreModelThenVoice()
        {
            Assert.That(ClipStore.ModelFolder(TtsBackendId.Gemini, "gemini-3.8-flash-tts"), Is.EqualTo("gemini-3.8-flash-tts"));
            Assert.That(ClipStore.ModelFolder(TtsBackendId.ChirpHD, "chirp3-hd"), Is.EqualTo("chirp3-hd"));
            Assert.That(ClipStore.ModelFolder(TtsBackendId.Azure, "neural"), Is.EqualTo("azure-neural"));
            Assert.That(ClipStore.VoiceFolder(TtsBackendId.Gemini, "Kore"), Is.EqualTo("kore"));
            Assert.That(ClipStore.VoiceFolder(TtsBackendId.ChirpHD, "en-GB-Chirp3-HD-Charon"), Is.EqualTo("en-GB-Chirp3-HD-Charon"));
        }

        [Test]
        public void MarkupFileName_KeepsTagsReadable()
        {
            Assert.That(ClipStore.MarkupFileName("Stay close. <pause len=\"short\"/> We move at dawn."),
                Is.EqualTo("Stay close. ‹pause len='short'∕› We move at dawn"));
            Assert.That(ClipStore.MarkupFileName("Why's it so quiet?\nNo comms: none*|"), Is.EqualTo("Why's it so quiet？ No comms꞉ none∗ǀ"));
            Assert.That(ClipStore.MarkupFileName("   "), Is.EqualTo("Line"));
        }

        [Test]
        public void Save_WithMarkupFileName_ImportsUnderTheLookAlikeName()
        {
            const string markup = "Wait... <pause len=\"short\"/> did you hear that?";
            var clip = ClipStore.SaveTake(Silence(), TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "kore", markup, m_Settings);
            Assert.That(clip.name, Is.EqualTo("Wait... ‹pause len='short'∕› did you hear that？"));
            Assert.That(AssetDatabase.GetAssetPath(clip), Does.StartWith(TempFolder + "/Generated/gemini-3.8-flash-lite-tts/kore/Wait... ‹pause"));
        }

        [Test]
        public void MarkupFileName_CutsLongTextAtAWord()
        {
            var name = ClipStore.MarkupFileName(string.Join(" ", System.Linq.Enumerable.Repeat("word", 40)), 80);
            Assert.That(name.Length, Is.LessThanOrEqualTo(81));
            Assert.That(ClipStore.MarkupFileName(string.Join(" ", System.Linq.Enumerable.Repeat("word", 100))).Length,
                Is.LessThanOrEqualTo(ClipStore.MaxMarkupFileNameLength + 1));
            Assert.That(name, Does.EndWith("word…"));
            foreach (var c in Path.GetInvalidFileNameChars()) Assert.That(name, Does.Not.Contain(c.ToString()));
        }

        [Test]
        public void EnsureWav_AddsHeaderToRawPcm()
        {
            var pcm = new byte[] { 1, 2, 3, 4 };
            var wav = WavUtility.EnsureWav(pcm, 24000);
            Assert.That(wav.Length, Is.EqualTo(48));
            Assert.That(WavUtility.IsWav(wav), Is.True);
            Assert.That(WavUtility.TryGetFormat(wav, out var rate, out var channels, out var bits), Is.True);
            Assert.That((rate, channels, bits), Is.EqualTo((24000, 1, 16)));
            Assert.That(System.BitConverter.ToInt32(wav, 4), Is.EqualTo(40));    // RIFF size
            Assert.That(System.BitConverter.ToInt32(wav, 28), Is.EqualTo(48000)); // byte rate
            Assert.That(System.BitConverter.ToInt32(wav, 40), Is.EqualTo(4));     // data size
            Assert.That(wav[44..], Is.EqualTo(pcm));
        }

        [Test]
        public void EnsureWav_LeavesWavUnchanged()
        {
            var wav = Silence(10);
            Assert.That(WavUtility.EnsureWav(wav, 16000), Is.SameAs(wav));
        }

        [Test]
        public void TryGetFormat_RejectsNonWav()
        {
            Assert.That(WavUtility.TryGetFormat(new byte[] { 0, 1, 2 }, out _, out _, out _), Is.False);
        }

        [Test]
        public void ClipPath_IsWhereTheFirstTakeOfThatMarkupIsSaved()
        {
            const string markup = "Hello <pause/> there.";
            var path = ClipStore.ClipPath(m_Settings, TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "Kore", markup);
            Assert.That(path, Is.EqualTo(TempFolder + "/Generated/gemini-3.8-flash-lite-tts/kore/Hello ‹pause∕› there.wav"));

            var first = ClipStore.SaveTake(Silence(), TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "Kore", markup, m_Settings);
            Assert.That(AssetDatabase.GetAssetPath(first), Is.EqualTo(path));
            var second = ClipStore.SaveTake(Silence(), TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "Kore", markup, m_Settings);
            Assert.That(AssetDatabase.GetAssetPath(second), Is.Not.EqualTo(path));   // later takes never replace it
        }

        [Test]
        public void SaveTake_KeepsOnlyTheStartOfTheMarkupInTheName()
        {
            const string line = "Why's it so quiet? There's been no comms chatter at all and it should be buzzing!";
            var clip = ClipStore.SaveTake(Silence(), TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "en-gb-storyteller-2", line, m_Settings);
            Assert.That(clip.name, Is.EqualTo("Why's it so quiet？ There's been no comms…"));
            Assert.That(clip.name.Length, Is.LessThanOrEqualTo(ClipStore.TakeFileNameLength));
            Assert.That(ClipStore.SaveTake(Silence(), TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "kore", "Short line.", m_Settings).name,
                Is.EqualTo("Short line"), "Windows drops a trailing dot");
            Assert.That(Path.GetFullPath(AssetDatabase.GetAssetPath(clip)).Length + " (999).meta".Length, Is.LessThanOrEqualTo(259));
        }

        [Test]
        public void MaxNameLength_KeepsTheFullPathWithinMaxPath()
        {
            const string folder = "Assets/Audio/TextToSpeech/Generated/gemini-3.8-flash-lite-tts/en-gb-storyteller-2";
            var max = ClipStore.MaxNameLength(folder);
            Assert.That(Path.GetFullPath(folder).Length + 1 + max + " (999).wav.meta".Length, Is.LessThanOrEqualTo(259));
            Assert.That(max, Is.GreaterThan(82));
            Assert.That(ClipStore.MaxNameLength("Assets/" + new string('x', 400)), Is.EqualTo(32));   // never absurdly short
        }
    }
}
