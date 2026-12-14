using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    /// <summary>
    /// Golden-file tests: Golden/*.voml in, Golden/{name}.{backend}.golden out (request body plus diagnostics).
    /// A leading &lt;!-- direction: ... --&gt; comment sets the line's Direction field.
    /// A missing .golden file is written from the current output and the test is marked Inconclusive;
    /// review the new file, then re-run. Delete a .golden file to regenerate it.
    /// </summary>
    public class TranslatorGoldenTests
    {
        static string GoldenDir => Path.GetFullPath("Packages/com.arlorean.text-to-speech/Tests/Editor/Golden");

        static readonly string[] k_AzureStyles = { "cheerful", "chat", "sad", "whispering" };

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (var file in Directory.GetFiles(GoldenDir, "*.voml").OrderBy(f => f))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                foreach (var backend in new[] { TtsBackendId.Gemini, TtsBackendId.ChirpHD, TtsBackendId.Azure })
                    yield return new TestCaseData(name, backend).SetName($"Golden_{name}_{backend}");
            }
        }

        VoiceActor m_Actor;
        TextToSpeechSettings m_Settings;

        [SetUp]
        public void SetUp()
        {
            m_Actor = ScriptableObject.CreateInstance<VoiceActor>();
            m_Actor.gemini.model = "gemini-3.8-flash-tts";   // pinned: the goldens predate Flash-Lite becoming the default
            m_Actor.gemini.baseStyle = "gravelly, weary veteran";
            m_Settings = ScriptableObject.CreateInstance<TextToSpeechSettings>();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(m_Actor);
            Object.DestroyImmediate(m_Settings);
        }

        IMarkupTranslator Translator(TtsBackendId id) => id switch
        {
            TtsBackendId.Gemini => new GeminiTranslator(),
            TtsBackendId.ChirpHD => new ChirpSsmlTranslator(),
            _ => new AzureSsmlTranslator(voice => voice == "en-GB-RyanNeural" ? k_AzureStyles : new string[0]),
        };

        [TestCaseSource(nameof(Cases))]
        public void Golden(string name, TtsBackendId backend)
        {
            var markup = File.ReadAllText(Path.Combine(GoldenDir, name + ".voml"));
            var direction = Regex.Match(markup, @"^\s*<!--\s*direction:\s*(.*?)\s*-->").Groups[1].Value;

            var diagnostics = new List<VomlDiagnostic>();
            var doc = VomlParser.Parse(markup, diagnostics);
            Assert.That(diagnostics.HasErrors(), Is.False, string.Join("\n", diagnostics));
            var ctx = new TtsLineContext { Actor = m_Actor, Direction = direction, Settings = m_Settings };
            var request = Translator(backend).Translate(doc, ctx, diagnostics);

            var actual = new StringBuilder()
                .Append(request.Body.Replace("\r\n", "\n")).Append('\n')
                .Append("--- diagnostics ---\n");
            foreach (var d in diagnostics) actual.Append(d).Append('\n');

            var goldenPath = Path.Combine(GoldenDir, $"{name}.{backend}.golden");
            if (!File.Exists(goldenPath))
            {
                File.WriteAllText(goldenPath, actual.ToString());
                Assert.Inconclusive($"Wrote new golden file {goldenPath}; review it and re-run.");
            }
            var expected = File.ReadAllText(goldenPath).Replace("\r\n", "\n");
            Assert.That(actual.ToString(), Is.EqualTo(expected));
        }

        [Test]
        public void AllRequests_AreWellFormed()
        {
            foreach (var file in Directory.GetFiles(GoldenDir, "*.voml"))
            {
                var diagnostics = new List<VomlDiagnostic>();
                var doc = VomlParser.Parse(File.ReadAllText(file), diagnostics);
                var ctx = new TtsLineContext { Actor = m_Actor, Direction = "", Settings = m_Settings };

                var gemini = Json.Parse(new GeminiTranslator().Translate(doc, ctx, diagnostics).Body);
                Assert.That(Json.Get(gemini, "input", 0, "content", 0, "text"), Is.Not.Null, file);

                var chirp = Json.Parse(new ChirpSsmlTranslator().Translate(doc, ctx, diagnostics).Body);
                var ssml = (string)Json.Get(chirp, "input", "ssml");
                Assert.DoesNotThrow(() => new System.Xml.XmlDocument().LoadXml(ssml), file);

                var azure = Translator(TtsBackendId.Azure).Translate(doc, ctx, diagnostics).Body;
                Assert.DoesNotThrow(() => new System.Xml.XmlDocument().LoadXml(azure), file);
            }
        }

        [Test]
        public void Gemini_ProsodyWords()
        {
            Assert.That(GeminiTranslator.ProsodyWords(new VomlProsody { Rate = "slow" }), Is.EqualTo("speaking slowly"));
            Assert.That(GeminiTranslator.ProsodyWords(new VomlProsody { Rate = "80%" }), Is.EqualTo("speaking slowly"));
            Assert.That(GeminiTranslator.ProsodyWords(new VomlProsody { Rate = "+20%" }), Is.EqualTo("speaking quickly"));
            Assert.That(GeminiTranslator.ProsodyWords(new VomlProsody { Pitch = "-2st", Volume = "x-loud" }), Is.EqualTo("lower pitch, very loudly"));
            Assert.That(GeminiTranslator.ProsodyWords(new VomlProsody { Rate = "medium" }), Is.EqualTo(""));
        }

        [Test]
        public void Gemini_FindsAudioInResponse()
        {
            // Shape of a real gemini-3.8-flash-tts response (Nov 2026), audio shortened.
            const string response = @"{""id"":""x"",""status"":""completed"",""usage"":{""total_tokens"":44,
                ""output_tokens_by_modality"":[{""modality"":""audio"",""tokens"":41}]},""service_tier"":""standard"",
                ""steps"":[{""content"":[{""data"":""QUJD"",""mime_type"":""audio/wav"",""type"":""audio""}],""type"":""model_output""}],
                ""object"":""interaction"",""model"":""gemini-3.8-flash-tts""}";
            Assert.That(GeminiTtsBackend.FindAudioBase64(Json.Parse(response)), Is.EqualTo("QUJD"));
        }

        [Test]
        public void Azure_ConvertsDbVolumeToPercent()
        {
            // Azure answers HTTP 400 to dB volumes; it takes signed percentages.
            Assert.That(AzureSsmlTranslator.AzureVolume("+2dB"), Is.EqualTo("+26%"));
            Assert.That(AzureSsmlTranslator.AzureVolume("-6dB"), Is.EqualTo("-50%"));
            Assert.That(AzureSsmlTranslator.AzureVolume("0dB"), Is.EqualTo("+0%"));
            Assert.That(AzureSsmlTranslator.AzureVolume("+20%"), Is.EqualTo("+20%"));
            Assert.That(AzureSsmlTranslator.AzureVolume("loud"), Is.EqualTo("loud"));
            Assert.That(AzureSsmlTranslator.AzureVolume(null), Is.Null);

            m_Settings.azureEmphasisAsProsody = true;
            var diagnostics = new List<VomlDiagnostic>();
            var doc = VomlParser.Parse("I <emph>never</emph> <prosody volume=\"-6dB\">said</prosody> that.", diagnostics);
            var ctx = new TtsLineContext { Actor = m_Actor, Direction = "", Settings = m_Settings };
            var body = Translator(TtsBackendId.Azure).Translate(doc, ctx, diagnostics).Body;
            Assert.That(body, Does.Contain("<prosody volume=\"+26%\">never</prosody>"));
            Assert.That(body, Does.Contain("<prosody volume=\"-50%\">said</prosody>"));
        }

        [Test]
        public void Azure_ParsesVoiceList()
        {
            const string json = @"[{""ShortName"":""en-GB-RyanNeural"",""Locale"":""en-GB"",""StyleList"":[""cheerful"",""chat""]},{""ShortName"":""en-GB-LibbyNeural"",""Locale"":""en-GB""}]";
            var voices = AzureVoiceCatalog.Parse(json);
            Assert.That(voices.Select(v => v.ShortName), Is.EqualTo(new[] { "en-GB-RyanNeural", "en-GB-LibbyNeural" }));
            Assert.That(voices[0].Styles, Is.EqualTo(new[] { "cheerful", "chat" }));
            Assert.That(voices[1].Styles, Is.Empty);
        }
    }
}
