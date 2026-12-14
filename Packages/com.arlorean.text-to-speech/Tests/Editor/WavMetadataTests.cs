using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class WavMetadataTests
    {
        const string TempFolder = "Assets/TextToSpeechTestTemp";
        const int Rate = 24000;

        static byte[] Silence(int samples = 2400) => WavUtility.EnsureWav(new byte[samples * 2], Rate);

        /// <summary>A Gemini-like WAV: fmt, data, then an odd-sized C2PA chunk (so a pad byte follows it).</summary>
        static byte[] WithC2pa(byte[] wav, out byte[] c2pa)
        {
            c2pa = new byte[6065];
            new System.Random(7).NextBytes(c2pa);
            var chunks = WavUtility.ReadChunks(wav);
            chunks.Add(("C2PA", c2pa));
            return WavUtility.WriteChunks(chunks);
        }

        static WavMetadata Sample() => new()
        {
            backend = "Gemini",
            model = "gemini-3.8-flash-lite-tts",
            voice = "en-gb-storyteller-2",
            actorName = "Sister",
            actorGuid = "0123456789abcdef0123456789abcdef",
            lineName = "Intro_01",
            lineGuid = "fedcba9876543210fedcba9876543210",
            markup = "Why's it so quiet? <pause/> There's been no comms chatter.",
            direction = "uneasy",
            createdUtc = "2026-11-09T17:30:06.0000000Z",
            durationSec = 0.1f,
            captions =
            {
                new CaptionSegment(0f, 0.04f, "Why's it so quiet?"),
                new CaptionSegment(0.04f, 0.1f, "There's been no comms chatter… ‹ok›"),
            },
            cost = new CostRecord
            {
                usd = 0.000216, basis = CostRecord.Billed, inputTokens = 3, outputTokens = 36,
                inputUsdPerMillionTokens = 0.5, outputUsdPerMillionTokens = 6, outputTokensPerSecond = 25,
            },
        };

        // ---------------------------------------------------------------- Chunk codec

        [Test]
        public void ChunkRoundTrip_KeepsEveryChunkAndSetsTheRiffSize()
        {
            var wav = WithC2pa(Silence(), out var c2pa);
            var chunks = WavUtility.ReadChunks(wav);

            Assert.That(chunks.Select(c => c.Id), Is.EqualTo(new[] { "fmt ", "data", "C2PA" }));
            Assert.That(chunks[2].Data, Is.EqualTo(c2pa));
            Assert.That(BitConverter.ToInt32(wav, 4), Is.EqualTo(wav.Length - 8));
            Assert.That(wav.Length % 2, Is.EqualTo(0), "the odd C2PA chunk is padded");
            Assert.That(WavUtility.WriteChunks(chunks), Is.EqualTo(wav));
        }

        [Test]
        public void WithMetadata_AppendsInfoCueAdtlAndVomdAfterTheOtherChunks()
        {
            var wav = WithC2pa(Silence(), out var c2pa);
            var tagged = WavUtility.WithMetadata(wav, Sample());
            var chunks = WavUtility.ReadChunks(tagged);

            Assert.That(chunks.Select(c => c.Id), Is.EqualTo(new[] { "fmt ", "data", "C2PA", "LIST", "cue ", "LIST", "vomd" }));
            Assert.That(chunks[2].Data, Is.EqualTo(c2pa), "C2PA bytes untouched");
            Assert.That(System.Text.Encoding.ASCII.GetString(chunks[3].Data, 0, 4), Is.EqualTo("INFO"));
            Assert.That(System.Text.Encoding.ASCII.GetString(chunks[5].Data, 0, 4), Is.EqualTo("adtl"));
            Assert.That(BitConverter.ToInt32(chunks[4].Data, 0), Is.EqualTo(2), "one cue per caption");
            Assert.That(BitConverter.ToInt32(chunks[4].Data, 4 + 24 + 4), Is.EqualTo(960), "second cue at 0.04 s × 24 kHz");
            Assert.That(BitConverter.ToInt32(tagged, 4), Is.EqualTo(tagged.Length - 8));

            var info = System.Text.Encoding.UTF8.GetString(chunks[3].Data);
            StringAssert.Contains("INAM", info);
            StringAssert.Contains("Why's it so quiet? There's been no comms chatter… ‹ok›", info);
            StringAssert.Contains("gemini-3.8-flash-lite-tts · en-gb-storyteller-2", info);
            StringAssert.Contains("2026-11-09", info);
        }

        [Test]
        public void WithMetadata_TwiceGivesTheSameBytes()
        {
            var once = WavUtility.WithMetadata(WithC2pa(Silence(), out _), Sample());
            var twice = WavUtility.WithMetadata(once, Sample());
            Assert.That(twice, Is.EqualTo(once));
        }

        [Test]
        public void WithMetadata_KeepsTheFormatAndAudioReadable()
        {
            var wav = Silence(1234);
            var tagged = WavUtility.WithMetadata(wav, Sample());

            Assert.That(WavUtility.TryGetFormat(tagged, out var rate, out var channels, out var bits), Is.True);
            Assert.That((rate, channels, bits), Is.EqualTo((Rate, 1, 16)));
            Assert.That(WavUtility.TryGetPcm16(tagged, out var pcm, out _, out _), Is.True);
            Assert.That(pcm.Length, Is.EqualTo(1234));
            Assert.That(WavUtility.Duration(tagged), Is.EqualTo(1234f / Rate).Within(1e-6));
        }

        [Test]
        public void TryReadMetadata_RoundTripsTheRecord()
        {
            var read = WavUtility.TryReadMetadata(WavUtility.WithMetadata(Silence(), Sample()));

            Assert.That(read, Is.Not.Null);
            Assert.That(read.version, Is.EqualTo(1));
            Assert.That(read.voice, Is.EqualTo("en-gb-storyteller-2"));
            Assert.That(read.lineGuid, Is.EqualTo("fedcba9876543210fedcba9876543210"));
            Assert.That(read.markup, Is.EqualTo(Sample().markup));
            Assert.That(read.captions.Select(c => c.text), Is.EqualTo(Sample().captions.Select(c => c.text)));
            Assert.That(read.captions[1].start, Is.EqualTo(0.04f).Within(1e-4));
            Assert.That(read.cost.basis, Is.EqualTo(CostRecord.Billed));
            Assert.That(read.cost.outputTokens, Is.EqualTo(36));
            Assert.That(read.cost.usd, Is.EqualTo(0.000216).Within(1e-9));
        }

        [Test]
        public void TryReadMetadata_IsNullWithoutAVomdChunk()
        {
            Assert.That(WavUtility.TryReadMetadata(WithC2pa(Silence(), out _)), Is.Null);
            Assert.That(WavUtility.TryReadMetadata(new byte[] { 1, 2, 3 }), Is.Null);
        }

        // ---------------------------------------------------------------- Caption text

        [TestCase("<sub alias=\"X\">Y</sub>", "Y")]
        [TestCase("Call <say-as as=\"characters\">NASA</say-as> now.", "Call NASA now.")]
        [TestCase("It's <phoneme ipa=\"təˈmɑːtəʊ\">tomato</phoneme>.", "It's tomato.")]
        [TestCase("Well <sound name=\"sigh\"/> fine.", "Well [sigh] fine.")]
        [TestCase("<emph>Stop</emph> <pause len=\"long\"/> right there <prosody rate=\"slow\">now</prosody> !", "Stop right there now!")]
        public void PlainText_ShowsTheDisplayedWords(string markup, string expected)
        {
            Assert.That(CaptionBuilder.PlainText(markup), Is.EqualTo(expected));
        }

        [Test]
        public void Segments_SplitsSentencesAndLongClauses()
        {
            Assert.That(CaptionBuilder.Segments("Why's it so quiet? There's been no comms chatter at all. It should be buzzing!"),
                Is.EqualTo(new[] { "Why's it so quiet?", "There's been no comms chatter at all.", "It should be buzzing!" }));

            var longSentence = "We waited by the gate for hours in the rain, and nobody came to tell us anything at all about the ship.";
            var parts = CaptionBuilder.Segments(longSentence);
            Assert.That(parts, Is.EqualTo(new[] { "We waited by the gate for hours in the rain,", "and nobody came to tell us anything at all about the ship." }));
            Assert.That(parts.All(p => p.Length <= CaptionBuilder.MaxSegmentLength), Is.True);
        }

        // ---------------------------------------------------------------- Caption timing

        /// <summary>Tones of the given lengths separated by silent gaps, with 100 ms of silence at both ends.</summary>
        static short[] Tones(float[] tones, float gap)
        {
            var samples = new List<short>();
            void Silent(float sec) { for (var i = 0; i < (int)(sec * Rate); i++) samples.Add(0); }
            Silent(0.1f);
            for (var t = 0; t < tones.Length; t++)
            {
                if (t > 0) Silent(gap);
                for (var i = 0; i < (int)(tones[t] * Rate); i++) samples.Add((short)(8000 * Math.Sin(2 * Math.PI * 220 * i / Rate)));
            }
            Silent(0.1f);
            return samples.ToArray();
        }

        [Test]
        public void Time_SnapsBoundariesToTheSilentGaps()
        {
            // Speech 0.1–3.5 s; gaps centred on 1.2 s and 2.4 s. Proportional by characters would put them at 1.1 and 2.5 s.
            var pcm = Tones(new[] { 1.0f, 1.0f, 1.0f }, 0.2f);
            var captions = CaptionTimer.Time(new[] { "Ten chars.", "Fourteen char.", "Ten chars." }, pcm, Rate);

            Assert.That(captions.Count, Is.EqualTo(3));
            Assert.That(captions[0].start, Is.EqualTo(0.1f).Within(0.02f));
            Assert.That(captions[0].end, Is.EqualTo(1.2f).Within(0.02f));
            Assert.That(captions[1].start, Is.EqualTo(captions[0].end));
            Assert.That(captions[1].end, Is.EqualTo(2.4f).Within(0.02f));
            Assert.That(captions[2].end, Is.EqualTo(3.5f).Within(0.02f));
        }

        [Test]
        public void Time_KeepsTheProportionalPositionWithoutAGap()
        {
            var pcm = Tones(new[] { 2.0f }, 0f);
            var captions = CaptionTimer.Time(new[] { "aaaa", "aaaaaaaaaaaa" }, pcm, Rate);

            Assert.That(captions[0].start, Is.EqualTo(0.1f).Within(0.02f));
            Assert.That(captions[0].end, Is.EqualTo(0.6f).Within(0.02f), "a quarter of the speech");
            Assert.That(captions[1].end, Is.EqualTo(2.1f).Within(0.02f));
        }

        [Test]
        public void Time_OfSilenceSpreadsTheWholeClip()
        {
            var captions = CaptionTimer.Time(new[] { "One.", "Two." }, new short[Rate], Rate);
            Assert.That(captions[0].start, Is.EqualTo(0f));
            Assert.That(captions[0].end, Is.EqualTo(0.5f).Within(1e-4));
            Assert.That(captions[1].end, Is.EqualTo(1f).Within(1e-4));
        }

        // ---------------------------------------------------------------- Unity import

        [Test]
        public void ClipWithMetadata_ImportsWithTheSameLength()
        {
            AssetDatabase.DeleteAsset(TempFolder);
            var settings = ScriptableObject.CreateInstance<TextToSpeechSettings>();
            settings.outputDirectory = TempFolder + "/Generated";
            try
            {
                var plain = WithC2pa(Silence(4801), out _);
                var a = ClipStore.Save(plain, "Plain", settings);
                var b = ClipStore.Save(WavUtility.WithMetadata(plain, Sample()), "Tagged", settings);

                Assert.That(b.samples, Is.EqualTo(a.samples));
                Assert.That(b.samples, Is.EqualTo(4801));
                Assert.That(b.length, Is.EqualTo(a.length));
                Assert.That(WavUtility.TryReadMetadata(System.IO.File.ReadAllBytes(AssetDatabase.GetAssetPath(b))), Is.Not.Null);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }
    }
}
