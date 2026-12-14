using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    /// <summary>The VoiceActor inspector's filtering, labelling and re-targeting logic, against the Nov 2026 Gemini library.</summary>
    public class VoicePickerTests
    {
        static List<GeminiVoiceCatalog.VoiceInfo> s_All;

        static List<GeminiVoiceCatalog.VoiceInfo> All =>
            s_All ??= GeminiVoiceCatalog.ParsePage(
                "{\"voices\": " + File.ReadAllText(Path.GetFullPath("Packages/com.arlorean.text-to-speech/Tests/Editor/Data/gemini-voices-all.json")) + "}",
                out _);

        [Test]
        public void FullLibraryFixture_Has2114Voices()
        {
            Assert.That(All.Count, Is.EqualTo(2114));
            Assert.That(All.Select(v => v.LanguageCode).Distinct().Count(), Is.EqualTo(39));
        }

        [Test]
        public void Gemini_GenderNone_EnGb_Lists117VoicesInThreeGenders()
        {
            var voices = VoiceActorEditor.FilterGemini(All, VoiceGender.Any, "en-GB", new GeminiVoiceFilter());
            Assert.That(voices.Count, Is.EqualTo(117));
            Assert.That(voices.Select(v => v.Gender).Distinct().OrderBy(g => g), Is.EqualTo(new[] { "female", "male", "neutral" }));
        }

        [TestCase(VoiceGender.Female, 70)]   // 69 female + 1 neutral
        [TestCase(VoiceGender.Male, 48)]     // 47 male + 1 neutral
        public void Gemini_Gender_EnGb_IncludesNeutral(VoiceGender gender, int expected)
        {
            var voices = VoiceActorEditor.FilterGemini(All, gender, "en-GB", new GeminiVoiceFilter());
            Assert.That(voices.Count, Is.EqualTo(expected));
        }

        [Test]
        public void Gemini_EnGb_LowPitch_Lists56()
        {
            var voices = VoiceActorEditor.FilterGemini(All, VoiceGender.Any, "en-GB", new GeminiVoiceFilter { pitch = "low" });
            Assert.That(voices.Count, Is.EqualTo(56));
        }

        [Test]
        public void Gemini_AllLanguages_FacetFilters()
        {
            Assert.That(VoiceActorEditor.FilterGemini(All, VoiceGender.Any, "", new GeminiVoiceFilter()).Count, Is.EqualTo(2114));
            Assert.That(VoiceActorEditor.FilterGemini(All, VoiceGender.Male, "", new GeminiVoiceFilter()).Count, Is.EqualTo(979 + 57));
            Assert.That(VoiceActorEditor.FilterGemini(All, VoiceGender.Female, "", new GeminiVoiceFilter()).Count, Is.EqualTo(1078 + 57));
            var winchester = VoiceActorEditor.FilterGemini(All, VoiceGender.Any,
                "en-GB", new GeminiVoiceFilter { accent = "Winchester English" });
            Assert.That(winchester.Count, Is.EqualTo(49));
            var gaming = VoiceActorEditor.FilterGemini(All, VoiceGender.Any,
                "", new GeminiVoiceFilter { useCase = "Entertainment & Gaming" });
            Assert.That(gaming.Count, Is.EqualTo(26));   // 24 single + 2 combined contexts
        }

        [Test]
        public void Gemini_AnyEnglish_Lists770_IncludingTheClassics()
        {
            var voices = VoiceActorEditor.FilterGemini(All, VoiceGender.Any, "en", new GeminiVoiceFilter());
            Assert.That(voices.Count, Is.EqualTo(770));
            Assert.That(voices.Any(v => v.Id == "kore"), Is.True);   // Kore is tagged en-US
        }

        [Test]
        public void Language_Matches_VariantLanguageAndAliases()
        {
            Assert.That(LanguageOptions.Matches("en-GB", "en"), Is.True);
            Assert.That(LanguageOptions.Matches("en-GB", "en-GB"), Is.True);
            Assert.That(LanguageOptions.Matches("en-US", "en-GB"), Is.False);
            Assert.That(LanguageOptions.Matches("eu-ES", "en"), Is.False);
            Assert.That(LanguageOptions.Matches("cmn-CN", "zh-CN"), Is.True);   // Chirp's code for Mandarin
            Assert.That(LanguageOptions.Matches("yue-HK", "zh"), Is.True);
            Assert.That(LanguageOptions.Matches("fr-FR", ""), Is.True);
        }

        [Test]
        public void Language_PickVariant_PrefersTheMainVariant()
        {
            var chirp = new[] { "cmn-CN", "en-AU", "en-GB", "en-US", "fr-CA", "fr-FR" };
            Assert.That(LanguageOptions.PickVariant("en", chirp), Is.EqualTo("en-US"));
            Assert.That(LanguageOptions.PickVariant("fr", chirp), Is.EqualTo("fr-FR"));
            Assert.That(LanguageOptions.PickVariant("en-GB", chirp), Is.EqualTo("en-GB"));
            Assert.That(LanguageOptions.PickVariant("zh-CN", chirp), Is.EqualTo("cmn-CN"));
            Assert.That(LanguageOptions.PickVariant("de-DE", chirp), Is.Null);
            Assert.That(LanguageOptions.PickVariant("", chirp), Is.Null);
        }

        [Test]
        public void Language_Items_AreTwoLevel()
        {
            var items = LanguageOptions.Items(new[] { "en-GB", "en-US", "de-DE" });
            Assert.That(items[0].Value, Is.EqualTo(""));
            Assert.That(items[0].Label, Is.EqualTo("Any"));

            var anyEnglish = items.Single(i => i.Value == "en");
            Assert.That(anyEnglish.Label, Is.EqualTo("Any English"));
            Assert.That(anyEnglish.Groups, Is.EqualTo(new[] { "English (en)" }));

            var gb = items.Single(i => i.Value == "en-GB");
            Assert.That(gb.Label, Is.EqualTo("United Kingdom (GB)"));
            Assert.That(gb.Groups, Is.EqualTo(new[] { "English (en)" }));
            Assert.That(gb.Display, Is.EqualTo("English › United Kingdom (GB)"));

            Assert.That(LanguageOptions.VariantLabel("es-419"), Is.EqualTo("Latin America (419)"));
            Assert.That(LanguageOptions.VariantLabel("ar-XA"), Is.EqualTo("World (001)"));   // Chirp's code, shown as Gemini's
            Assert.That(LanguageOptions.GroupLabel("yue"), Is.EqualTo("Cantonese (yue)"));

            // A language with one variant has no "Any …" entry.
            Assert.That(items.Any(i => i.Value == "de"), Is.False);
            Assert.That(items.Single(i => i.Value == "de-DE").Groups, Is.EqualTo(new[] { "German (de)" }));
        }

        [Test]
        public void Language_VoiceGroups_NestByLanguageWhenBroad()
        {
            Assert.That(LanguageOptions.VoiceGroups("en-GB", ""), Is.EqualTo(new[] { "English (en)", "United Kingdom (GB)" }));
            Assert.That(LanguageOptions.VoiceGroups("en-GB", "en"), Is.EqualTo(new[] { "United Kingdom (GB)" }));
            Assert.That(LanguageOptions.VoiceGroups("en-GB", "en-GB"), Is.Empty);
        }

        [Test]
        public void Gemini_Label_UsesRoleThenGroup_AndLanguageWhenAll()
        {
            var sami = All.Single(v => v.Id == "en-us-sami");
            Assert.That(VoiceActorEditor.GeminiLabel(sami, false), Is.EqualTo("Sami · Nature Documentary Narrator"));
            Assert.That(VoiceActorEditor.GeminiLabel(sami, true), Is.EqualTo("Sami · Nature Documentary Narrator · en-US"));
            var kore = All.Single(v => v.Id == "kore");
            Assert.That(VoiceActorEditor.GeminiLabel(kore, false), Is.EqualTo("Kore · News & Podcast Host"));
            Assert.That(VoiceActorEditor.GeminiLabel(sami, false), Does.Not.Contain("(female)"));
        }

        [Test]
        public void Gemini_OfflineClassics_OnlyGenderApplies()
        {
            var classics = GeminiVoiceCatalog.Classics
                .Select(c => new GeminiVoiceCatalog.VoiceInfo { Id = c.Name.ToLowerInvariant(), DisplayName = c.Name, Gender = c.Gender })
                .ToList();
            var filter = new GeminiVoiceFilter { pitch = "low" };
            Assert.That(VoiceActorEditor.FilterGemini(classics, VoiceGender.Any, "en-GB", filter).Count, Is.EqualTo(30));
            Assert.That(VoiceActorEditor.FilterGemini(classics, VoiceGender.Female, "en-GB", filter).Count, Is.EqualTo(14));
        }

        static List<ChirpVoiceCatalog.VoiceInfo> Chirp(string language, params (string Name, string Gender)[] voices) =>
            voices.Select(v => new ChirpVoiceCatalog.VoiceInfo
            {
                Name = $"{language}-Chirp3-HD-{v.Name}", LanguageCode = language, ShortName = v.Name, Gender = v.Gender,
            }).ToList();

        [Test]
        public void Chirp_Retarget_KeepsTheNameInTheNewLanguage()
        {
            var auVoices = Chirp("en-AU", ("Achernar", "female"), ("Charon", "male"));
            Assert.That(VoiceActorEditor.RetargetChirp("en-GB-Chirp3-HD-Charon", "en-AU", VoiceGender.Any, auVoices),
                Is.EqualTo("en-AU-Chirp3-HD-Charon"));
        }

        [Test]
        public void Chirp_Retarget_FallsBackToTheActorsGender()
        {
            var ruVoices = Chirp("ru-RU", ("Achernar", "female"), ("Puck", "male"));
            Assert.That(VoiceActorEditor.RetargetChirp("en-GB-Chirp3-HD-Charon", "ru-RU", VoiceGender.Male, ruVoices),
                Is.EqualTo("ru-RU-Chirp3-HD-Puck"));
            Assert.That(VoiceActorEditor.RetargetChirp("en-GB-Chirp3-HD-Charon", "ru-RU", VoiceGender.Female, ruVoices),
                Is.EqualTo("ru-RU-Chirp3-HD-Achernar"));
        }

        [Test]
        public void Azure_Retarget_PicksTheFirstVoiceOfTheGender()
        {
            var voices = new List<AzureVoiceCatalog.VoiceInfo>
            {
                new() { ShortName = "en-GB-RyanNeural", Locale = "en-GB", Gender = "Male" },
                new() { ShortName = "en-AU-NatashaNeural", Locale = "en-AU", Gender = "Female" },
                new() { ShortName = "en-AU-WilliamNeural", Locale = "en-AU", Gender = "Male" },
            };
            Assert.That(VoiceActorEditor.RetargetAzure("en-AU", VoiceGender.Male, voices), Is.EqualTo("en-AU-WilliamNeural"));
            Assert.That(VoiceActorEditor.RetargetAzure("en-AU", VoiceGender.Female, voices), Is.EqualTo("en-AU-NatashaNeural"));
            Assert.That(VoiceActorEditor.RetargetAzure("fr-FR", VoiceGender.Any, voices), Is.Null);
        }

        [Test]
        public void Gender_NeutralVoicesMatchMaleAndFemale_OnceUnderAny()
        {
            Assert.That(VoiceActorEditor.MatchesGender("neutral", VoiceGender.Male), Is.True);
            Assert.That(VoiceActorEditor.MatchesGender("neutral", VoiceGender.Female), Is.True);
            Assert.That(VoiceActorEditor.MatchesGender("female", VoiceGender.Male), Is.False);
            Assert.That(VoiceActorEditor.MatchesGender("male", VoiceGender.Any), Is.True);
            Assert.That(VoiceActorEditor.MatchesGender("male", (VoiceGender)3), Is.True);   // an old "Neutral" asset reads as Any
            var any = VoiceActorEditor.FilterGemini(All, VoiceGender.Any, "en-GB", new GeminiVoiceFilter());
            Assert.That(any.Count(v => v.Id == "en-gb-assistant-11"), Is.EqualTo(1));
        }

        [Test]
        public void Models_OfferBothGeminiModelsAtTheTop_FlashLiteFirst()
        {
            Assert.That(VoiceActorEditor.Models.Select(m => m.Label),
                Is.EqualTo(new[] { "Gemini Flash-Lite TTS", "Gemini Flash TTS", "Chirp 3 HD", "Azure AI Speech" }));
            var actor = ScriptableObject.CreateInstance<VoiceActor>();
            try { Assert.That(VoiceActorEditor.ModelValue(actor), Is.EqualTo("gemini-3.8-flash-lite-tts")); }
            finally { Object.DestroyImmediate(actor); }
        }

        [Test]
        public void NoVoicesMessage_NamesGenderAndLanguage()
        {
            Assert.That(VoiceActorEditor.NoVoicesMessage("Chirp 3 HD", VoiceGender.Female, "xx-YY"), Is.EqualTo("No female Chirp 3 HD voices for xx-YY"));
        }

        [Test]
        public void WithCurrent_KeepsAnUnknownStoredValueVisible()
        {
            var items = new[] { new PickerItem("kore", "Kore"), new PickerItem("puck", "Puck") };
            Assert.That(PickerItem.WithCurrent(items, "Kore").Count, Is.EqualTo(2));   // case-insensitive match
            var withUnknown = PickerItem.WithCurrent(items, "voice_123");
            Assert.That(withUnknown[0].Value, Is.EqualTo("voice_123"));
            Assert.That(withUnknown[0].Label, Is.EqualTo("voice_123 (not in list)"));
            Assert.That(withUnknown[0].Stale, Is.True);
            Assert.That(PickerItem.WithCurrent(items, "Kore").Any(i => i.Stale), Is.False);
        }

        [Test]
        public void Step_MovesThroughEnabledItemsAndClampsAtTheEnds()
        {
            var items = new[] { new PickerItem("a", "A"), PickerItem.Message("No voices"), new PickerItem("b", "B"), new PickerItem("c", "C") };
            Assert.That(PickerItem.Step(items, "a", 1), Is.EqualTo("b"));    // skips the disabled message row
            Assert.That(PickerItem.Step(items, "b", -1), Is.EqualTo("a"));
            Assert.That(PickerItem.Step(items, "c", 1), Is.EqualTo("c"));
            Assert.That(PickerItem.Step(items, "a", -1), Is.EqualTo("a"));
            Assert.That(PickerItem.Step(items, "gone", 1), Is.EqualTo("a"));
            Assert.That(PickerItem.Step(items, "gone", -1), Is.EqualTo("c"));
            Assert.That(PickerItem.Step(new[] { PickerItem.Message("none") }, "", 1), Is.Null);
        }

        [Test]
        public void DisplayOrder_ListsRootItemsThenGroupsFemaleMaleFirst()
        {
            var items = new[]
            {
                new PickerItem("z", "Zed", "Zulu"), new PickerItem("m1", "M1", "Male"), new PickerItem("root", "Root"),
                new PickerItem("f1", "F1", "Female"), new PickerItem("a", "Alpha", "Alpha"),
            };
            Assert.That(VoicePickerField.DisplayOrder(items).Select(i => i.Value), Is.EqualTo(new[] { "root", "f1", "m1", "a", "z" }));
        }

        [Test]
        public void GeminiFeatures_SplitsTheDescriptionIntoBullets()
        {
            var tutor = All.First(v => v.Id == "en-gb-tutor-14");
            var features = VoiceActorEditor.GeminiFeatures(tutor);
            Assert.That(features.Take(4), Is.EqualTo(new[]
            {
                "32-year-old Tutor from Winchester", "Speaks with a Winchester English accent", "Currently on the phone",
                "Sounds confident and clear",
            }));
            Assert.That(features, Does.Contain("Winchester English accent (en-GB)"));
            Assert.That(features, Does.Contain("Male, low pitch"));
            Assert.That(VoiceActorEditor.Bullets(features), Does.StartWith("• 32-year-old Tutor from Winchester\n• Speaks"));
            Assert.That(VoiceActorEditor.Bullets(new List<string>()), Is.Null);
        }

        [Test]
        public void ExcludedMessage_NamesTheFiltersThatExcludeTheValue()
        {
            Assert.That(VoiceActorEditor.ExcludedMessage("Kore", "voice", new[] { "Gender: Male" }),
                Is.EqualTo("‘Kore’ doesn't match Gender: Male. Picking another voice will remove it from the list."));
            Assert.That(VoiceActorEditor.JoinAnd(new[] { "a", "b", "c" }), Is.EqualTo("a, b and c"));
            Assert.That(VoiceActorEditor.JoinAnd(new[] { "a", "b" }), Is.EqualTo("a and b"));
        }
    }
}
