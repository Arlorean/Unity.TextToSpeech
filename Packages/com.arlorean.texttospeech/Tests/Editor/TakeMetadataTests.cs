using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class TakeMetadataTests
    {
        const string TempFolder = "Assets/TextToSpeechTestTemp";
        const string k_UsageFile = "Temp/TextToSpeechUsageTakeTest.json";
        const int Rate = 24000;

        TextToSpeechSettings m_Settings;
        string m_RealUsagePath;

        [SetUp]
        public void SetUp()
        {
            AssetDatabase.DeleteAsset(TempFolder);
            m_Settings = ScriptableObject.CreateInstance<TextToSpeechSettings>();
            m_Settings.outputDirectory = TempFolder + "/Generated";
            m_RealUsagePath = UsageTally.FilePath;
            UsageTally.FilePath = k_UsageFile;
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(m_Settings);
            AssetDatabase.DeleteAsset(TempFolder);
            UsageTally.FilePath = m_RealUsagePath;
            if (File.Exists(k_UsageFile)) File.Delete(k_UsageFile);
        }

        /// <summary>Two 1 s tones with a 300 ms gap: "speech" from 0.1 to 2.4 s.</summary>
        static byte[] TwoTones()
        {
            var samples = new short[(int)(2.5f * Rate)];
            for (var i = 0; i < samples.Length; i++)
            {
                var t = i / (float)Rate;
                var on = t >= 0.1f && t < 1.1f || t >= 1.4f && t < 2.4f;
                samples[i] = on ? (short)(8000 * Math.Sin(2 * Math.PI * 220 * t)) : (short)0;
            }
            var pcm = new byte[samples.Length * 2];
            Buffer.BlockCopy(samples, 0, pcm, 0, pcm.Length);
            return WavUtility.EnsureWav(pcm, Rate);
        }

        static TtsResult Result(byte[] wav) => new()
        {
            Wav = wav,
            SampleRate = Rate,
            InputTokens = 9,
            OutputTokens = 63,
            Request = new TtsRequest { Model = "gemini-3.8-flash-lite-tts", Voice = "en-gb-storyteller-2" },
        };

        [Test]
        public void BuildMetadata_TimesTheCaptionsAndBillsTheTokens()
        {
            var meta = TextToSpeechGenerator.BuildMetadata(TtsBackendId.Gemini, Result(TwoTones()),
                "Why's it so quiet? <pause/> <sub alias=\"comms\">Comms</sub> are dead.", "uneasy", null, null, "Intro_01",
                "2026-11-09T18:00:00.0000000Z", m_Settings);

            Assert.That(meta.captions.Select(c => c.text), Is.EqualTo(new[] { "Why's it so quiet?", "Comms are dead." }));
            Assert.That(meta.captions[0].start, Is.EqualTo(0.1f).Within(0.02f));
            Assert.That(meta.captions[0].end, Is.EqualTo(1.25f).Within(0.02f), "snapped to the gap centre");
            Assert.That(meta.captions[1].end, Is.EqualTo(2.4f).Within(0.02f));
            Assert.That(meta.durationSec, Is.EqualTo(2.5f).Within(1e-4));
            Assert.That(meta.cost.basis, Is.EqualTo(CostRecord.Billed));
            Assert.That(meta.cost.usd, Is.EqualTo((9 * 0.5 + 63 * 6.0) / 1e6).Within(1e-12));
            Assert.That(meta.cost.outputTokensPerSecond, Is.EqualTo(25.2).Within(1e-3));
            Assert.That(meta.lineName, Is.EqualTo("Intro_01"));
            Assert.That(meta.backend, Is.EqualTo("Gemini"));
        }

        [Test]
        public void SaveTake_WithMetadata_EmbedsItAndImportsTheSameAudio()
        {
            var wav = TwoTones();
            var meta = TextToSpeechGenerator.BuildMetadata(TtsBackendId.Gemini, Result(wav), "One. Two.", "", null, null, "Line",
                "2026-11-09T18:00:00.0000000Z", m_Settings);
            var clip = ClipStore.SaveTake(wav, TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "en-gb-storyteller-2", "One. Two.", m_Settings, meta);

            var path = AssetDatabase.GetAssetPath(clip);
            Assert.That(path, Is.EqualTo(ClipStore.ClipPath(m_Settings, TtsBackendId.Gemini, "gemini-3.8-flash-lite-tts", "en-gb-storyteller-2", "One. Two.")));
            Assert.That(clip.samples, Is.EqualTo((int)(2.5f * Rate)));

            var read = WavUtility.TryReadMetadata(File.ReadAllBytes(path));
            Assert.That(read.captions.Select(c => c.text), Is.EqualTo(new[] { "One.", "Two." }));
            Assert.That(read.cost.outputTokens, Is.EqualTo(63));
            Assert.That(read.CaptionText, Is.EqualTo("One. Two."));
        }

        [Test]
        public void ClipHeader_CachesByPathAndWriteTime()
        {
            var wav = TwoTones();
            var meta = TextToSpeechGenerator.BuildMetadata(TtsBackendId.Gemini, Result(wav), "One. Two.", "", null, null, "Line",
                "2026-11-09T18:00:00.0000000Z", m_Settings);
            var tagged = AssetDatabase.GetAssetPath(ClipStore.Save(WavUtility.WithMetadata(wav, meta), "Tagged", m_Settings));
            var plain = AssetDatabase.GetAssetPath(ClipStore.Save(wav, "Plain", m_Settings));

            var before = ClipMetadataHeader.Reads;
            Assert.That(ClipMetadataHeader.Read(tagged).CaptionText, Is.EqualTo("One. Two."));
            Assert.That(ClipMetadataHeader.Read(tagged), Is.Not.Null);
            Assert.That(ClipMetadataHeader.Reads - before, Is.EqualTo(1), "the second read is cached");

            Assert.That(ClipMetadataHeader.Read(plain), Is.Null);
            Assert.That(ClipMetadataHeader.Read(plain), Is.Null);
            Assert.That(ClipMetadataHeader.Reads - before, Is.EqualTo(2), "a clip without metadata is cached too");

            File.SetLastWriteTimeUtc(tagged, DateTime.UtcNow.AddMinutes(1));
            ClipMetadataHeader.Read(tagged);
            Assert.That(ClipMetadataHeader.Reads - before, Is.EqualTo(3), "a rewritten file is read again");
        }

        [Test]
        public void ClipHeader_CostLineNamesTheBasisAndRates()
        {
            const string recorded = "2026-11-09T12:00:00.0000000Z";
            var line = ClipMetadataHeader.CostLine(new CostRecord { usd = 0.00066, basis = CostRecord.Billed, outputTokens = 108 }, recorded);
            Assert.That(line, Is.EqualTo("$0.00066 billed (2026-11-09) · 108 audio tokens"));
            Assert.That(ClipMetadataHeader.CostLine(new CostRecord { usd = 0.0022, basis = CostRecord.Billed, characters = 73 }, recorded),
                Is.EqualTo("$0.0022 billed (2026-11-09) · 73 characters"));
            Assert.That(ClipMetadataHeader.CostLine(null, null), Is.EqualTo("Cost unknown"));
        }

        [Test]
        public void ClipHeader_TimedTextHasOneLinePerSegment()
        {
            var text = ClipMetadataHeader.TimedText(new[] { new CaptionSegment(0.3f, 1.8f, "Hold position."), new CaptionSegment(1.8f, 4f, "We move on my signal.") });
            Assert.That(text, Is.EqualTo("0.3–1.8 s  Hold position.\n1.8–4.0 s  We move on my signal."));
        }

        [Test]
        public void Backfill_WritesASharedClipOnceForItsOwner_AndIsIdempotent()
        {
            const string backupRoot = "Temp/TextToSpeechBackfillTest";
            if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true);
            try
            {
                var clip = ClipStore.Save(TwoTones(), "Shared", m_Settings);
                var path = AssetDatabase.GetAssetPath(clip);
                var samples = clip.samples;
                GeneratedTake Take() => new()
                {
                    clip = clip, backend = TtsBackendId.Gemini, model = "gemini-3.8-flash-tts", voice = "kore",
                    markupSnapshot = "Why's it so quiet? Comms are dead.", createdUtc = "2026-11-09T11:44:39.3870347Z",
                };
                var a = ScriptableObject.CreateInstance<DialogueLine>();
                a.takes.Add(Take());
                AssetDatabase.CreateAsset(a, TempFolder + "/A.asset");
                var b = ScriptableObject.CreateInstance<DialogueLine>();
                b.takes.Add(Take());
                b.currentClip = clip;
                AssetDatabase.CreateAsset(b, TempFolder + "/B.asset");

                var first = CaptionBackfill.Embed(new[] { a, b }, m_Settings, backupRoot);
                Assert.That((first.Written, first.AlreadyEmbedded, first.TakesUpdated, first.Failed.Count), Is.EqualTo((1, 0, 2, 0)), first.ToString());
                Assert.That(first.Shared.Single(), Does.Contain("written for B").And.Contain("also a take of A"));
                Assert.That(File.Exists(Path.Combine(first.BackupPath, path)), Is.True, "backed up before writing");
                Assert.That(WavUtility.TryReadMetadata(File.ReadAllBytes(Path.Combine(first.BackupPath, path))), Is.Null, "the backup is the original");

                var meta = WavUtility.TryReadMetadata(File.ReadAllBytes(path));
                Assert.That(meta.lineName, Is.EqualTo("B"));
                Assert.That(meta.cost.basis, Is.EqualTo(CostRecord.Derived));
                Assert.That(meta.cost.outputTokens, Is.EqualTo((int)Math.Ceiling(2.5 * m_Settings.geminiOutputTokensPerSecond)));
                Assert.That(a.takes[0].captions.Select(c => c.text), Is.EqualTo(new[] { "Why's it so quiet?", "Comms are dead." }));
                Assert.That(b.takes[0].costBasis, Is.EqualTo(CostRecord.Derived));
                Assert.That(AssetDatabase.LoadAssetAtPath<AudioClip>(path).samples, Is.EqualTo(samples));

                var bytes = File.ReadAllBytes(path);
                var second = CaptionBackfill.Embed(new[] { b, a }, m_Settings, backupRoot);
                Assert.That((second.Written, second.AlreadyEmbedded, second.TakesUpdated), Is.EqualTo((0, 1, 0)), second.ToString());
                Assert.That(second.BackupPath, Is.Null);
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
            }
            finally
            {
                if (Directory.Exists(backupRoot)) Directory.Delete(backupRoot, true);
            }
        }

        [Test]
        public void ApplyCost_CopiesTheRecordOntoTheTake()
        {
            var take = new GeneratedTake();
            TextToSpeechGenerator.ApplyCost(take, new CostRecord { usd = 0.001, basis = CostRecord.Billed, outputTokens = 40, inputTokens = 2 });
            Assert.That((take.costUsd, take.costBasis, take.outputTokens, take.inputTokens), Is.EqualTo((0.001, "billed", 40, 2)));

            TextToSpeechGenerator.ApplyCost(take, null);
            Assert.That(take.costUsd, Is.EqualTo(-1));
        }

        [Test]
        public void CurrentCaptions_AreTheCurrentTakes()
        {
            var line = ScriptableObject.CreateInstance<DialogueLine>();
            var clipA = AudioClip.Create("a", 10, 1, Rate, false);
            var clipB = AudioClip.Create("b", 10, 1, Rate, false);
            try
            {
                Assert.That(line.CurrentCaptions, Is.Empty);
                line.takes.Add(new GeneratedTake { clip = clipA, captions = { new CaptionSegment(0, 1, "A") } });
                line.takes.Add(new GeneratedTake { clip = clipB, captions = { new CaptionSegment(0, 0.5f, "B1"), new CaptionSegment(0.5f, 1, "B2") } });
                line.currentClip = clipA;

                Assert.That(line.CurrentCaptions.Select(c => c.text), Is.EqualTo(new[] { "A" }));
                line.currentClip = clipB;
                Assert.That(line.CaptionAt(0.7f).text, Is.EqualTo("B2"));
                Assert.That(line.CaptionAt(1.2f), Is.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(clipA);
                UnityEngine.Object.DestroyImmediate(clipB);
                UnityEngine.Object.DestroyImmediate(line);
            }
        }
    }
}
