using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class CostEstimatorTests
    {
        const string k_TestFile = "Temp/TextToSpeechUsageCostTest.json";
        const string FlashLite = "gemini-3.8-flash-lite-tts";
        const string Flash = "gemini-3.8-flash-tts";

        string m_RealPath;
        TextToSpeechSettings m_Settings;

        [SetUp]
        public void SetUp()
        {
            m_RealPath = UsageTally.FilePath;
            if (File.Exists(k_TestFile)) File.Delete(k_TestFile);
            UsageTally.FilePath = k_TestFile;
            m_Settings = ScriptableObject.CreateInstance<TextToSpeechSettings>();
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(m_Settings);
            UsageTally.FilePath = m_RealPath;
            if (File.Exists(k_TestFile)) File.Delete(k_TestFile);
        }

        static VomlDocument Doc(string markup)
        {
            var diagnostics = new List<VomlDiagnostic>();
            var doc = VomlParser.Parse(markup, diagnostics);
            Assert.That(diagnostics.HasErrors(), Is.False, string.Join("\n", diagnostics.Select(d => d.Message)));
            return doc;
        }

        static string Words(int n) => string.Join(" ", Enumerable.Repeat("word", n)) + ".";

        [TestCase(FlashLite, 0.01152)]
        [TestCase(Flash, 0.01728)]
        public void Estimate_150WordsAt32TokensPerSecond_MatchesTheNotes(string model, double expectedUsd)
        {
            m_Settings.geminiOutputTokensPerSecond = 32;
            var e = CostEstimator.Estimate(new TtsRequest { Model = model }, TtsBackendId.Gemini, Doc(Words(150)), null, m_Settings);

            Assert.That(e.seconds, Is.EqualTo(60f).Within(1e-3));
            Assert.That(e.outputTokens, Is.EqualTo(1920));
            Assert.That(e.inputTokens, Is.EqualTo(0), "no body, no input tokens");
            Assert.That(e.usd, Is.EqualTo(expectedUsd).Within(1e-9));
            StringAssert.StartsWith("≈ $0.01", e.Label);
        }

        [Test]
        public void Estimate_PausesAddTheirMilliseconds()
        {
            var plain = CostEstimator.EstimateSeconds(Doc("One two three."), 150, m_Settings);
            var paused = CostEstimator.EstimateSeconds(Doc("One <pause ms=\"700\"/> two <pause len=\"long\"/> three."), 150, m_Settings);

            Assert.That(plain, Is.EqualTo(1.2f).Within(1e-4));
            Assert.That(paused - plain, Is.EqualTo(0.7f + m_Settings.pauseLongMs / 1000f).Within(1e-4));
        }

        [Test]
        public void Estimate_UsesTheVoicesOwnWordsPerMinute()
        {
            var e = CostEstimator.Estimate(new TtsRequest { Model = FlashLite }, TtsBackendId.Gemini, Doc(Words(100)), 200, m_Settings);
            Assert.That(e.seconds, Is.EqualTo(30f).Within(1e-3));
        }

        [Test]
        public void Estimate_GeminiInputIsCharactersOverFour()
        {
            var request = new TtsRequest
            {
                Model = FlashLite,
                Body = "{\"input\":[{\"type\":\"user_input\",\"content\":[{\"type\":\"text\",\"text\":\"Testing, one two three.\"}]}]}",
            };
            var e = CostEstimator.Estimate(request, TtsBackendId.Gemini, Doc("Testing, one two three."), null, m_Settings);
            Assert.That(e.inputTokens, Is.EqualTo(6), "23 characters ÷ 4, rounded up");
        }

        [Test]
        public void Estimate_Chirp_BillsCharactersAndNotesTheFreeAllowance()
        {
            UsageTally.Add(TtsBackendId.ChirpHD, 1000);
            var request = new TtsRequest { Body = "{\"input\":{\"ssml\":\"<speak>Hello there.</speak>\"}}" };
            var e = CostEstimator.Estimate(request, TtsBackendId.ChirpHD, Doc("Hello there."), null, m_Settings);

            Assert.That(e.characters, Is.EqualTo(27));
            Assert.That(e.usd, Is.EqualTo(27 * 30 / 1e6).Within(1e-12));
            Assert.That(e.freeCharsLeft, Is.EqualTo(999_000));
            StringAssert.Contains("999,000 characters left", e.breakdown);
            StringAssert.Contains("likely free", e.breakdown);
        }

        [Test]
        public void FindUsage_ReadsTheInteractionsResponse()
        {
            var json = File.ReadAllText(Path.GetFullPath("Packages/com.arlorean.text-to-speech/Tests/Editor/Data/gemini-interactions-response.json"));
            Assert.That(GeminiTtsBackend.FindUsage(Json.Parse(json)), Is.EqualTo(((int?)3, (int?)36)));
        }

        [Test]
        public void FindUsage_AcceptsGenerateContentUsageMetadata_AndNullsWhenMissing()
        {
            Assert.That(GeminiTtsBackend.FindUsage(Json.Parse("{\"usageMetadata\":{\"promptTokenCount\":5,\"candidatesTokenCount\":50}}")),
                Is.EqualTo(((int?)5, (int?)50)));
            Assert.That(GeminiTtsBackend.FindUsage(Json.Parse("{\"steps\":[]}")), Is.EqualTo(((int?)null, (int?)null)));
        }

        [Test]
        public void Actual_GeminiWithUsage_IsBilledAndRecordsTheRates()
        {
            var result = new TtsResult { Request = new TtsRequest { Model = FlashLite }, InputTokens = 3, OutputTokens = 36 };
            var cost = CostEstimator.Actual(result, TtsBackendId.Gemini, 1.44f, m_Settings);

            Assert.That(cost.basis, Is.EqualTo(CostRecord.Billed));
            Assert.That(cost.usd, Is.EqualTo((3 * 0.5 + 36 * 6.0) / 1e6).Within(1e-12));
            Assert.That(cost.outputTokensPerSecond, Is.EqualTo(25).Within(1e-3));
            Assert.That(cost.outputUsdPerMillionTokens, Is.EqualTo(6));
        }

        [Test]
        public void Actual_GeminiWithoutUsage_IsDerivedFromTheClipLength()
        {
            m_Settings.geminiOutputTokensPerSecond = 25;
            var cost = CostEstimator.Actual(new TtsResult { Request = new TtsRequest { Model = Flash } }, TtsBackendId.Gemini, 2f, m_Settings);

            Assert.That(cost.basis, Is.EqualTo(CostRecord.Derived));
            Assert.That(cost.outputTokens, Is.EqualTo(50));
            Assert.That(cost.usd, Is.EqualTo(50 * 9.0 / 1e6).Within(1e-12));
        }

        [Test]
        public void Actual_Azure_BillsTheWholeBody()
        {
            var body = "<speak version='1.0'><voice name='en-GB-SoniaNeural'>Hi.</voice></speak>";
            var cost = CostEstimator.Actual(new TtsResult { Request = new TtsRequest { Body = body } }, TtsBackendId.Azure, 1f, m_Settings);

            Assert.That(cost.characters, Is.EqualTo(body.Length));
            Assert.That(cost.usd, Is.EqualTo(body.Length * 15 / 1e6).Within(1e-12));
            Assert.That(cost.basis, Is.EqualTo(CostRecord.Billed));
        }

        [Test]
        public void Calibration_OverridesTheDefaultAndSurvivesTheMonthReset()
        {
            m_Settings.geminiOutputTokensPerSecond = 32;
            UsageTally.AddCalibration(FlashLite, 1.44, 36);
            UsageTally.AddCalibration(FlashLite, 0.56, 14);
            UsageTally.Add(TtsBackendId.Gemini, 10, new DateTime(2030, 1, 1));   // a new month resets the character tally only

            UsageTally.FilePath = k_TestFile;   // read back from disk
            Assert.That(CostEstimator.TokensPerSecond(FlashLite, m_Settings, out var calibrated), Is.EqualTo(25).Within(1e-9));
            Assert.That(calibrated, Is.True);
            Assert.That(UsageTally.GetCalibration(FlashLite).takes, Is.EqualTo(2));
            Assert.That(CostEstimator.TokensPerSecond(Flash, m_Settings, out calibrated), Is.EqualTo(32));
            Assert.That(calibrated, Is.False);
        }

        [TestCase(-1, "$?")]
        [TestCase(0, "$0")]
        [TestCase(0.0002175, "$0.00022")]
        [TestCase(0.00116, "$0.0012")]
        [TestCase(0.01152, "$0.012")]
        [TestCase(0.5, "$0.50")]
        [TestCase(1.5, "$1.50")]
        public void FormatUsd_ShowsSubCentAmounts(double usd, string expected)
        {
            Assert.That(CostRecord.FormatUsd(usd), Is.EqualTo(expected));
        }
    }
}
