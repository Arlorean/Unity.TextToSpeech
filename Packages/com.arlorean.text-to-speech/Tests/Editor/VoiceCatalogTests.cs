using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class VoiceCatalogTests
    {
        static string Fixture(string name) =>
            File.ReadAllText(Path.Combine(Path.GetFullPath("Packages/com.arlorean.text-to-speech/Tests/Editor/Data"), name));

        [Test]
        public void Gemini_ParsePage_ReadsVoicesAndNextToken()
        {
            var voices = GeminiVoiceCatalog.ParsePage(Fixture("gemini-voices-page1.json"), out var next);

            Assert.That(voices.Select(v => v.Id), Is.EqualTo(new[] { "ar-001-advisor-1", "en-gb-advisor-1", "en-us-sami", "en-us-zali", "kore" }));
            Assert.That(next, Is.EqualTo("TOKEN2"));

            var sami = voices.Single(v => v.Id == "en-us-sami");
            Assert.That(sami.DisplayName, Is.EqualTo("Sami"));
            Assert.That(sami.LanguageCode, Is.EqualTo("en-US"));
            Assert.That(sami.Accent, Is.EqualTo("East Coast"));
            Assert.That(sami.PersonaGroup, Is.EqualTo("Storyteller & Narrator"));
            Assert.That(sami.Role, Is.EqualTo("Nature Documentary Narrator"));
            Assert.That(sami.Gender, Is.EqualTo("female"));
            Assert.That(sami.Pitch, Is.EqualTo("low"));
            Assert.That(sami.UseCases, Is.EqualTo(new[] { "Content & Media" }));
            Assert.That(sami.Description, Does.StartWith("64-year-old Nature Documentary Narrator"));

            var advisor = voices.Single(v => v.Id == "en-gb-advisor-1");
            Assert.That(advisor.PersonaGroup, Is.EqualTo("High-Trust Advisor"));
            Assert.That(advisor.Role, Is.EqualTo("Lawyer"));

            var kore = voices.Single(v => v.Id == "kore");
            Assert.That(kore.PersonaGroup, Is.EqualTo("News & Podcast Host"));
            Assert.That(kore.Role, Is.Null);
        }

        [Test]
        public void Gemini_ParsePage_LastPageHasNoToken()
        {
            var voices = GeminiVoiceCatalog.ParsePage("{\"voices\": []}", out var next);
            Assert.That(voices, Is.Empty);
            Assert.That(next, Is.Null);
        }

        [Test]
        public void Gemini_ParseVoice_NormalisesPodcasterAndConversational_AndSplitsUseCases()
        {
            var record = Json.Parse(
                "{\"id\":\"x-1\",\"display_name\":\"X\",\"persona\":\"Podcaster\",\"gender\":\"MALE\",\"pitch\":\"High\"," +
                "\"context\":\"Conversational | Enterprise Agent\"}");
            var v = GeminiVoiceCatalog.ParseVoice(record);

            Assert.That(v.PersonaGroup, Is.EqualTo("News & Podcast Host"));
            Assert.That(v.UseCases, Is.EqualTo(new[] { "Conversational / Edu", "Enterprise Agent" }));
            Assert.That(v.Gender, Is.EqualTo("male"));
            Assert.That(v.Pitch, Is.EqualTo("high"));
        }

        [Test]
        public void Gemini_Find_IgnoresCase()
        {
            // Works whether the library is loaded or only the 30-voice fallback is present.
            Assert.That(GeminiVoiceCatalog.Find("KORE")?.Id, Is.EqualTo("kore"));
            Assert.That(GeminiVoiceCatalog.Find("Kore")?.Gender, Is.EqualTo("female"));
            Assert.That(GeminiVoiceCatalog.Find("no-such-voice-xyz"), Is.Null);
        }

        [Test]
        public void Gemini_Classics_AreThirtyWithDescriptors()
        {
            Assert.That(GeminiVoiceCatalog.Classics.Length, Is.EqualTo(30));
            Assert.That(GeminiVoiceCatalog.ClassicDescriptor("charon"), Is.EqualTo("Informative"));
            Assert.That(GeminiVoiceCatalog.ClassicDescriptor("Sami"), Is.Null);
        }

        [Test]
        public void Chirp_Parse_KeepsOnlyChirp3HdVoices()
        {
            var voices = ChirpVoiceCatalog.Parse(
                "{\"voices\": [" +
                "{\"languageCodes\": [\"ar-XA\"], \"name\": \"ar-XA-Chirp3-HD-Achernar\", \"ssmlGender\": \"FEMALE\", \"naturalSampleRateHertz\": 24000}," +
                "{\"languageCodes\": [\"en-GB\"], \"name\": \"en-GB-Neural2-A\", \"ssmlGender\": \"FEMALE\", \"naturalSampleRateHertz\": 24000}" +
                "]}");

            Assert.That(voices.Count, Is.EqualTo(1));
            Assert.That(voices[0].Name, Is.EqualTo("ar-XA-Chirp3-HD-Achernar"));
            Assert.That(voices[0].LanguageCode, Is.EqualTo("ar-XA"));
            Assert.That(voices[0].ShortName, Is.EqualTo("Achernar"));
            Assert.That(voices[0].Gender, Is.EqualTo("female"));
        }

        [Test]
        public void Azure_Parse_ReadsLocaleName()
        {
            var voices = AzureVoiceCatalog.Parse(
                "[{\"ShortName\": \"en-GB-RyanNeural\", \"Locale\": \"en-GB\", \"LocaleName\": \"English (United Kingdom)\", " +
                "\"DisplayName\": \"Ryan\", \"Gender\": \"Male\", \"StyleList\": [\"cheerful\", \"chat\"]}]");

            Assert.That(voices.Count, Is.EqualTo(1));
            Assert.That(voices[0].LocaleName, Is.EqualTo("English (United Kingdom)"));
            Assert.That(voices[0].Styles, Is.EqualTo(new[] { "cheerful", "chat" }));
        }

        [Test]
        public void Azure_Parse_ReadsVoiceTagsForTheDetails()
        {
            var voices = AzureVoiceCatalog.Parse(
                "[{\"ShortName\": \"en-US-AvaNeural\", \"Locale\": \"en-US\", \"LocaleName\": \"English (United States)\", " +
                "\"DisplayName\": \"Ava\", \"LocalName\": \"Ava\", \"Gender\": \"Female\", \"VoiceType\": \"Neural\", " +
                "\"WordsPerMinute\": \"150\", \"VoiceTag\": {\"TailoredScenarios\": [\"Chat\", \"Narration\"], " +
                "\"VoicePersonalities\": [\"Warm\", \"Confident\"]}}]");

            var ava = voices[0];
            Assert.That(ava.Personalities, Is.EqualTo(new[] { "Warm", "Confident" }));
            Assert.That(ava.Scenarios, Is.EqualTo(new[] { "Chat", "Narration" }));
            Assert.That(ava.WordsPerMinute, Is.EqualTo(150));
            var features = VoiceActorEditor.AzureFeatures(ava);
            Assert.That(features, Is.EqualTo(new[]
            {
                "English (United States) (en-US)", "Female · Neural", "Personality: Warm, Confident", "Suited to: Chat, Narration",
                "About 150 words per minute",
            }));
        }

        [Test]
        public void LanguageNames_LabelsCodesDotNetDoesNotKnow()
        {
            Assert.That(LanguageNames.Label("yue-HK"), Is.EqualTo("yue-HK · Cantonese (Hong Kong)"));
            Assert.That(LanguageNames.Label("cmn-CN"), Is.EqualTo("cmn-CN · Mandarin Chinese (China)"));
            Assert.That(LanguageNames.Label("en-GB"), Does.StartWith("en-GB · English"));
            Assert.That(LanguageNames.Label("zz-ZZ-nonsense"), Is.EqualTo("zz-ZZ-nonsense"));
        }
    }
}
