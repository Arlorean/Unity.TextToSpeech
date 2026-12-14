using System;
using System.IO;
using NUnit.Framework;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class UsageTallyTests
    {
        const string k_TestFile = "Temp/TextToSpeechUsageTest.json";
        static readonly DateTime k_November = new(2026, 11, 3);
        static readonly DateTime k_December = new(2026, 12, 1);

        string m_RealPath;

        [SetUp]
        public void SetUp()
        {
            m_RealPath = UsageTally.FilePath;
            if (File.Exists(k_TestFile)) File.Delete(k_TestFile);
            UsageTally.FilePath = k_TestFile;
        }

        [TearDown]
        public void TearDown()
        {
            UsageTally.FilePath = m_RealPath;
            if (File.Exists(k_TestFile)) File.Delete(k_TestFile);
        }

        [Test]
        public void Add_AccumulatesPerBackend_AndPersists()
        {
            UsageTally.Add(TtsBackendId.Gemini, 10, k_November);
            UsageTally.Add(TtsBackendId.Gemini, 5, k_November);
            UsageTally.Add(TtsBackendId.ChirpHD, 7, k_November);

            UsageTally.FilePath = k_TestFile;   // drop the cache so the file is read back
            Assert.That(UsageTally.Get(TtsBackendId.Gemini, k_November), Is.EqualTo(15));
            Assert.That(UsageTally.Get(TtsBackendId.ChirpHD, k_November), Is.EqualTo(7));
            Assert.That(UsageTally.Get(TtsBackendId.Azure, k_November), Is.EqualTo(0));
        }

        [Test]
        public void NewMonth_StartsFromZero()
        {
            UsageTally.Add(TtsBackendId.Azure, 100, k_November);
            Assert.That(UsageTally.Get(TtsBackendId.Azure, k_December), Is.EqualTo(0), "a stale month reads as zero");

            UsageTally.Add(TtsBackendId.Azure, 3, k_December);
            Assert.That(UsageTally.Get(TtsBackendId.Azure, k_December), Is.EqualTo(3));
            Assert.That(UsageTally.Get(TtsBackendId.Azure, k_November), Is.EqualTo(0), "the old month was replaced");
            Assert.That(File.ReadAllText(k_TestFile), Does.Contain("2026-12"));
        }

        [Test]
        public void CountCharacters_MatchesHowEachServiceBills()
        {
            var gemini = new TtsRequest { Body = @"{""input"":[{""type"":""user_input"",""content"":[{""type"":""text"",""text"":""Hello""},{""type"":""text"",""text"":""there""}]}]}" };
            Assert.That(UsageTally.CountCharacters(TtsBackendId.Gemini, gemini), Is.EqualTo(10), "spoken text only");

            var chirp = new TtsRequest { Body = @"{""input"":{""ssml"":""<speak>Hi</speak>""}}" };
            Assert.That(UsageTally.CountCharacters(TtsBackendId.ChirpHD, chirp), Is.EqualTo("<speak>Hi</speak>".Length), "SSML including tags");

            var azure = new TtsRequest { Body = "<speak>Hi</speak>" };
            Assert.That(UsageTally.CountCharacters(TtsBackendId.Azure, azure), Is.EqualTo(17));
        }
    }
}
