using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// VoiceActor inspector. Model picks the service (and Gemini model); only that model's fields are shown. Every
    /// voice, language and style is picked from a fixed list fetched from the services (no free-text option fields).
    /// Gender, Language and Accent filter the voice list; the match count sits above Voice and the picked voice's
    /// features below it. A value the filters exclude stays picked, with a warning. Model-specific settings sit under a
    /// collapsed Advanced foldout. Sample speaks the actor's sample markup, saving each (voice, markup) result so
    /// replaying it costs nothing.
    /// </summary>
    [CustomEditor(typeof(VoiceActor))]
    public class VoiceActorEditor : UnityEditor.Editor
    {
        /// <summary>Gemini's Pitch, Style and Use case filters are hidden for now and treated as Any (they may return).</summary>
        static readonly bool s_ShowGeminiFacets = false;

        /// <summary>The Model dropdown: each Gemini model is its own entry. Value is gemini.model for Gemini, else a fixed key.</summary>
        internal static readonly (string Value, string Label, TtsBackendId Backend)[] Models =
        {
            ("gemini-3.8-flash-lite-tts", "Gemini Flash-Lite TTS", TtsBackendId.Gemini),
            ("gemini-3.8-flash-tts", "Gemini Flash TTS", TtsBackendId.Gemini),
            ("chirp3-hd", "Chirp 3 HD", TtsBackendId.ChirpHD),
            ("azure", "Azure AI Speech", TtsBackendId.Azure),
        };

        /// <summary>The actor's entry in <see cref="Models"/>.</summary>
        internal static string ModelValue(VoiceActor actor) => actor.defaultBackend switch
        {
            TtsBackendId.Gemini => actor.gemini.model ?? "",
            TtsBackendId.ChirpHD => "chirp3-hd",
            _ => "azure",
        };

        VoiceActor Actor => (VoiceActor)target;

        readonly List<Action> m_Refreshers = new();
        (bool Gemini, bool Chirp, bool Azure) m_Loaded;

        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            BuildModel(root);
            BuildGender(root);
            BuildLanguage(root);

            BuildGemini(Panel(root, TtsBackendId.Gemini));
            BuildChirp(Panel(root, TtsBackendId.ChirpHD));
            BuildAzure(Panel(root, TtsBackendId.Azure));

            var advanced = new Foldout { text = "Advanced", value = false, viewDataKey = "TextToSpeech.VoiceActorEditor.Advanced", style = { marginTop = 4 } };
            root.Add(advanced);
            Panel(advanced, TtsBackendId.Gemini).Add(new PropertyField(Prop("gemini.baseStyle")));
            Panel(advanced, TtsBackendId.ChirpHD).Add(new PropertyField(Prop("chirp.speakingRate")));
            BuildAzureAdvanced(Panel(advanced, TtsBackendId.Azure));

            BuildSample(root);

            root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            // The voice lists arrive asynchronously and keys can change in Project Settings.
            root.schedule.Execute(() =>
            {
                if (target == null) return;
                if ((GeminiVoiceCatalog.IsLoaded, ChirpVoiceCatalog.IsLoaded, AzureVoiceCatalog.IsLoaded) != m_Loaded) Refresh();
                else if (ClipLibrary.Version != m_LibraryVersion && !m_SampleGenerating) RefreshSample();   // a clip was saved or deleted
                UpdateSampleButton();
            }).Every(250);
            GeminiVoiceCatalog.EnsureLoading();
            ChirpVoiceCatalog.EnsureLoading();
            AzureVoiceCatalog.EnsureLoading();

            Refresh();
            return root;
        }

        SerializedProperty Prop(string path) => serializedObject.FindProperty(path);

        void Refresh()
        {
            if (target == null) return;
            serializedObject.Update();
            m_Loaded = (GeminiVoiceCatalog.IsLoaded, ChirpVoiceCatalog.IsLoaded, AzureVoiceCatalog.IsLoaded);
            foreach (var refresh in m_Refreshers) refresh();
            UpdateSampleButton();
        }

        /// <summary>Writes string properties through the SerializedObject (so Undo works), then refreshes.</summary>
        void Set(params (string Path, string Value)[] values)
        {
            serializedObject.Update();
            foreach (var (path, value) in values) Prop(path).stringValue = value;
            serializedObject.ApplyModifiedProperties();
            Refresh();
        }

        /// <summary>A container shown only while <paramref name="backend"/> is the selected model's service.</summary>
        VisualElement Panel(VisualElement parent, TtsBackendId backend)
        {
            var panel = new VisualElement();
            return Add(parent, panel, () => panel.style.display = Actor.defaultBackend == backend ? DisplayStyle.Flex : DisplayStyle.None);
        }

        T Add<T>(VisualElement parent, T field, Action refresh) where T : VisualElement
        {
            parent.Add(field);
            m_Refreshers.Add(refresh);
            return field;
        }

        VoicePickerField Picker(VisualElement parent, string label, Func<List<PickerItem>> items, string path, Action<string> set = null)
        {
            var field = new VoicePickerField(label, items, () => Prop(path).stringValue, set ?? (v => Set((path, v))));
            return Add(parent, field, field.Refresh);
        }

        ChoiceField Choice(VisualElement parent, string label, Func<List<PickerItem>> items, string path, Action<string> set = null)
        {
            var field = new ChoiceField(label, items, () => Prop(path).stringValue, set ?? (v => Set((path, v))));
            return Add(parent, field, field.Refresh);
        }

        static Label Note() => new()
        {
            style =
            {
                fontSize = 10, whiteSpace = WhiteSpace.Normal, opacity = 0.8f,
                marginLeft = 3, marginRight = 3, marginBottom = 2,
            },
        };

        /// <summary>A warning box shown while <paramref name="message"/> returns text. Add it after the fields it reads.</summary>
        void Warn(VisualElement parent, Func<string> message)
        {
            var box = new HelpBox("", HelpBoxMessageType.Warning);
            Add(parent, box, () =>
            {
                var text = message();
                box.text = text ?? "";
                box.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
            });
        }

        /// <summary>The picked value's name when the field only lists it because the filters exclude it, else null.</summary>
        static string StaleName(VoicePickerField field) =>
            field.Current is { Stale: true } c && !string.IsNullOrEmpty(c.Value) ? c.Display.Replace(" (not in list)", "") : null;

        /// <summary>"‘Kore’ doesn't match Gender: Male. Picking another voice will remove it from the list."</summary>
        internal static string ExcludedMessage(string name, string what, IReadOnlyList<string> reasons)
        {
            var why = reasons.Count == 0 ? "the current filters" : JoinAnd(reasons);
            return $"‘{name}’ doesn't match {why}. Picking another {what} will remove it from the list.";
        }

        /// <summary>"a", "a and b", "a, b and c".</summary>
        internal static string JoinAnd(IReadOnlyList<string> parts) =>
            parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

        static string MatchCount(int count, string filters) =>
            count == 1 ? $"1 voice matches {filters}" : $"{count:N0} voices match {filters}";

        // ---------------------------------------------------------------- Model and Gender

        void BuildModel(VisualElement root)
        {
            var field = new ChoiceField("Model", () => Models.Select(m => new PickerItem(m.Value, m.Label)).ToList(),
                () => ModelValue(Actor), OnModelPicked)
            {
                tooltip = "The text-to-speech model this actor speaks with. A line can still override the service.",
            };
            Add(root, field, field.Refresh);
        }

        void OnModelPicked(string value)
        {
            var index = Array.FindIndex(Models, m => m.Value == value);
            if (index < 0) return;
            var model = Models[index];
            serializedObject.Update();
            Prop(nameof(VoiceActor.defaultBackend)).intValue = (int)model.Backend;
            if (model.Backend == TtsBackendId.Gemini) Prop("gemini.model").stringValue = model.Value;
            serializedObject.ApplyModifiedProperties();
            Refresh();
        }

        void BuildGender(VisualElement root)
        {
            var field = new ChoiceField("Gender",
                () => Enum.GetValues(typeof(VoiceGender)).Cast<VoiceGender>().Select(g => new PickerItem(g.ToString(), g.ToString())).ToList(),
                () => Enum.IsDefined(typeof(VoiceGender), Actor.gender) ? Actor.gender.ToString() : nameof(VoiceGender.Any),
                value =>
                {
                    if (!Enum.TryParse(value, out VoiceGender gender)) return;
                    serializedObject.Update();
                    Prop(nameof(VoiceActor.gender)).intValue = (int)gender;
                    serializedObject.ApplyModifiedProperties();
                    Refresh();
                })
            {
                tooltip = "Filters the voice list. Voices the service tags neutral are listed under both Male and Female.",
            };
            Add(root, field, field.Refresh);
        }

        // ---------------------------------------------------------------- Language and Accent

        void BuildLanguage(VisualElement root)
        {
            var language = Picker(root, "Language", () => PickerItem.WithCurrent(LanguageOptions.Items(LanguageOptions.Codes()), Actor.language),
                nameof(VoiceActor.language), OnLanguagePicked);
            language.tooltip = "Filters the voice list by the voice's language. Picking a variant also moves the Chirp 3 HD " +
                               "and Azure voices to it. Gemini voices can speak any language.";
            Warn(root, () => StaleName(language) is { } name
                ? $"‘{name}’ isn't a language any service offers. Picking another language will remove it from the list."
                : null);

            var accentPanel = new VisualElement();
            Add(root, accentPanel, () => accentPanel.style.display = Actor.defaultBackend == TtsBackendId.Gemini ? DisplayStyle.Flex : DisplayStyle.None);
            var accent = Picker(accentPanel, "Accent", AccentItems, "geminiFilter.accent");
            accent.tooltip = "Filters the Gemini voices by accent. Chirp 3 HD and Azure voices take their accent from the language.";
            m_Refreshers.Add(() => accent.SetEnabled(GeminiVoiceCatalog.IsLoaded));
            Warn(accentPanel, () => GeminiVoiceCatalog.IsLoaded && StaleName(accent) is { } name
                ? ExcludedMessage(name, "accent", new[] { $"Language: {LanguageOptions.Display(Actor.language)}" })
                : null);
        }

        /// <summary>
        /// Sets the language filter and moves the Chirp and Azure voices to a matching variant if they aren't in one
        /// already. The Gemini voice and accent stay as they are; a warning says when the new language excludes them.
        /// </summary>
        void OnLanguagePicked(string language)
        {
            var changes = new List<(string, string)> { (nameof(VoiceActor.language), language) };

            if (!LanguageOptions.Matches(Actor.chirp.languageCode, language)
                && LanguageOptions.PickVariant(language, ChirpVoiceCatalog.Languages()) is { } chirpLanguage)
            {
                changes.Add(("chirp.languageCode", chirpLanguage));
                changes.Add(("chirp.voiceName",
                    RetargetChirp(Actor.chirp.voiceName, chirpLanguage, Actor.gender, ChirpVoiceCatalog.VoicesFor(chirpLanguage))));
            }

            if (AzureVoiceCatalog.IsLoaded && !LanguageOptions.Matches(Actor.azure.languageCode, language)
                && LanguageOptions.PickVariant(language, AzureVoiceCatalog.Locales().Select(l => l.Locale)) is { } locale
                && RetargetAzure(locale, Actor.gender, AzureVoiceCatalog.Voices) is { } azureVoice)
            {
                changes.Add(("azure.languageCode", locale));
                changes.Add(("azure.voiceName", azureVoice));
                changes.Add(("azure.defaultStyle", SupportedStyle(azureVoice)));
            }

            Set(changes.ToArray());
        }

        /// <summary>
        /// "Any", then the Gemini accents in the language, nested by language and variant when the filter is broad.
        /// A stored accent outside the language stays listed (first).
        /// </summary>
        List<PickerItem> AccentItems()
        {
            var language = Actor.language;
            var items = new List<PickerItem> { new("", "Any") };
            items.AddRange(GeminiVoiceCatalog.Voices
                .Where(v => !string.IsNullOrEmpty(v.LanguageCode) && !string.IsNullOrEmpty(v.Accent) && LanguageOptions.Matches(v.LanguageCode, language))
                .Select(v => (v.Accent, Code: LanguageOptions.Canonical(v.LanguageCode)))
                .Distinct()
                .OrderBy(a => a.Accent, StringComparer.CurrentCultureIgnoreCase)
                .Select(a => new PickerItem(a.Accent, a.Accent, LanguageOptions.VoiceGroups(a.Code, language), null)));
            var current = Actor.geminiFilter.accent ?? "";
            return PickerItem.WithCurrent(items, current, new PickerItem(current, current));
        }

        static bool MatchesLanguage(GeminiVoiceCatalog.VoiceInfo v, string language) =>
            v.LanguageCode == null || LanguageOptions.Matches(v.LanguageCode, language);

        // ---------------------------------------------------------------- Gemini

        void BuildGemini(VisualElement panel)
        {
            var offline = new HelpBox(
                "Showing the 30 classic voices — the full library loads when a Gemini key is set (Project Settings › Text to Speech).",
                HelpBoxMessageType.Info);
            Add(panel, offline, () => offline.style.display = GeminiVoiceCatalog.IsLoaded ? DisplayStyle.None : DisplayStyle.Flex);

            if (s_ShowGeminiFacets)
            {
                Choice(panel, "Pitch", () => new List<PickerItem>
                {
                    new("", "Any"), new("low", "Low"), new("medium", "Medium"), new("high", "High"),
                }, "geminiFilter.pitch");
                Choice(panel, "Style", () => FacetItems(v => v.PersonaGroup), "geminiFilter.style");
                Choice(panel, "Use case", () => FacetItems(null, v => v.UseCases), "geminiFilter.useCase");
            }

            var count = Note();
            Add(panel, count, () => count.text = MatchCount(GeminiMatches().Count,
                s_ShowGeminiFacets ? "Gender, Language, Accent, Pitch, Style and Use case" : "Gender, Language and Accent"));

            var voice = Picker(panel, "Voice", GeminiVoiceItems, "gemini.voice");
            Warn(panel, () =>
            {
                if (StaleName(voice) is not { } name) return null;
                var known = GeminiVoiceCatalog.Find(Actor.gemini.voice);
                if (known == null)
                    return GeminiVoiceCatalog.IsLoaded
                        ? $"‘{name}’ isn't in the Gemini voice library. Picking another voice will remove it from the list."
                        : null;   // an extended voice while only the classics are listed: the info box above explains
                return ExcludedMessage(known.DisplayName, "voice", GeminiExclusions(known));
            });
            Details(panel, () => GeminiVoiceCatalog.Find(Actor.gemini.voice) is { } v ? GeminiFeatures(v) : null);
        }

        /// <summary>The Gemini filters in effect: Accent only while Pitch, Style and Use case are hidden.</summary>
        GeminiVoiceFilter ActiveGeminiFilter =>
            s_ShowGeminiFacets ? Actor.geminiFilter : new GeminiVoiceFilter { accent = Actor.geminiFilter.accent };

        List<GeminiVoiceCatalog.VoiceInfo> GeminiMatches() =>
            FilterGemini(GeminiVoiceCatalog.Voices, Actor.gender, Actor.language, ActiveGeminiFilter);

        /// <summary>Which filters exclude <paramref name="v"/>, e.g. ["Gender: Male", "Accent: Liverpool English"].</summary>
        List<string> GeminiExclusions(GeminiVoiceCatalog.VoiceInfo v)
        {
            var reasons = new List<string>();
            if (!MatchesGender(v.Gender, Actor.gender)) reasons.Add($"Gender: {Actor.gender}");
            if (v.LanguageCode == null) return reasons;   // the offline classics carry no language or facets
            if (!LanguageOptions.Matches(v.LanguageCode, Actor.language)) reasons.Add($"Language: {LanguageOptions.Display(Actor.language)}");
            var filter = ActiveGeminiFilter;
            if (!Facet(filter.accent, v.Accent)) reasons.Add($"Accent: {filter.accent}");
            if (!Facet(filter.pitch, v.Pitch)) reasons.Add($"Pitch: {filter.pitch}");
            if (!Facet(filter.style, v.PersonaGroup)) reasons.Add($"Style: {filter.style}");
            if (!string.IsNullOrEmpty(filter.useCase) && !v.UseCases.Contains(filter.useCase, StringComparer.OrdinalIgnoreCase))
                reasons.Add($"Use case: {filter.useCase}");
            return reasons;
        }

        /// <summary>"Any" plus the facet's values among voices in the selected language.</summary>
        List<PickerItem> FacetItems(Func<GeminiVoiceCatalog.VoiceInfo, string> single,
            Func<GeminiVoiceCatalog.VoiceInfo, IEnumerable<string>> many = null)
        {
            var language = Actor.language;
            var voices = GeminiVoiceCatalog.Voices.Where(v => MatchesLanguage(v, language));
            var values = single != null ? GeminiVoiceCatalog.Distinct(voices, single) : GeminiVoiceCatalog.DistinctMany(voices, many);
            var items = new List<PickerItem> { new("", "Any") };
            items.AddRange(values.Select(v => new PickerItem(v, v)));
            return items;
        }

        List<PickerItem> GeminiVoiceItems()
        {
            var language = Actor.language;
            var showLanguage = !LanguageOptions.IsVariant(language);
            var items = GeminiMatches().Select(v => new PickerItem(v.Id, GeminiLabel(v, showLanguage),
                LanguageOptions.VoiceGroups(v.LanguageCode, language), null, Bullets(GeminiFeatures(v)))).ToList();
            if (items.Count == 0) items.Add(PickerItem.Message(NoVoicesMessage("Gemini", Actor.gender, language, " match these filters")));

            // The stored voice stays listed even when the filters exclude it.
            var current = Actor.gemini.voice ?? "";
            var known = GeminiVoiceCatalog.Find(current);
            return PickerItem.WithCurrent(items, current,
                known != null ? new PickerItem(current, GeminiLabel(known, true), null, null, Bullets(GeminiFeatures(known))) : null);
        }

        static bool Facet(string filter, string value) =>
            string.IsNullOrEmpty(filter) || string.Equals(filter, value, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The voices matching the actor's gender, language and the Gemini filters. The offline classics carry no
        /// language or facets, so only gender applies to them.
        /// </summary>
        internal static List<GeminiVoiceCatalog.VoiceInfo> FilterGemini(IEnumerable<GeminiVoiceCatalog.VoiceInfo> voices,
            VoiceGender gender, string language, GeminiVoiceFilter filter)
        {
            filter ??= new GeminiVoiceFilter();
            return voices.Where(v =>
                MatchesGender(v.Gender, gender)
                && (v.LanguageCode == null
                    || LanguageOptions.Matches(v.LanguageCode, language)
                    && Facet(filter.pitch, v.Pitch)
                    && Facet(filter.style, v.PersonaGroup)
                    && Facet(filter.accent, v.Accent)
                    && (string.IsNullOrEmpty(filter.useCase) || v.UseCases.Contains(filter.useCase, StringComparer.OrdinalIgnoreCase))))
                .ToList();
        }

        /// <summary>"Sami · Nature Documentary Narrator", plus " · en-US" when the list spans several variants.</summary>
        internal static string GeminiLabel(GeminiVoiceCatalog.VoiceInfo v, bool showLanguage)
        {
            var detail = v.Role ?? v.PersonaGroup ?? v.Description;
            var label = string.IsNullOrEmpty(detail) ? v.DisplayName : $"{v.DisplayName} · {detail}";
            return showLanguage && !string.IsNullOrEmpty(v.LanguageCode) ? $"{label} · {v.LanguageCode}" : label;
        }

        static readonly Dictionary<GeminiVoiceCatalog.VoiceInfo, List<string>> s_GeminiFeatures = new();

        /// <summary>
        /// The voice's key features, one per bullet: each sentence of its description, then accent, gender and pitch,
        /// persona and use cases. Cached per voice (the list rebuilds on every edit).
        /// </summary>
        internal static List<string> GeminiFeatures(GeminiVoiceCatalog.VoiceInfo v)
        {
            if (s_GeminiFeatures.TryGetValue(v, out var cached)) return cached;
            var features = new List<string>();
            features.AddRange(Sentences(v.Description));

            if (!string.IsNullOrEmpty(v.Accent))
                features.Add(string.IsNullOrEmpty(v.LanguageCode) ? $"{v.Accent} accent" : $"{v.Accent} accent ({v.LanguageCode})");
            else if (!string.IsNullOrEmpty(v.LanguageCode))
                features.Add(LanguageOptions.Display(v.LanguageCode));

            var gender = Capitalise(v.Gender);
            if (!string.IsNullOrEmpty(gender) || !string.IsNullOrEmpty(v.Pitch))
                features.Add(string.IsNullOrEmpty(v.Pitch) ? gender : string.IsNullOrEmpty(gender) ? $"{Capitalise(v.Pitch)} pitch" : $"{gender}, {v.Pitch} pitch");
            if (!string.IsNullOrEmpty(v.Persona)) features.Add($"Persona: {v.Persona}");
            if (v.UseCases.Count > 0) features.Add($"Use case: {string.Join(", ", v.UseCases)}");
            if (v.LanguageCode == null) features.Add("Speaks any language");

            s_GeminiFeatures[v] = features;
            return features;
        }

        /// <summary>Splits a description into sentences without their final full stop.</summary>
        internal static IEnumerable<string> Sentences(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) yield break;
            foreach (var part in CaptionBuilder.SentenceBreak.Split(text.Trim()))
            {
                var s = part.Trim();
                if (s.EndsWith(".") && !s.EndsWith("..")) s = s.Substring(0, s.Length - 1);
                if (s.Length > 0) yield return s;
            }
        }

        static string Capitalise(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        // ---------------------------------------------------------------- Chirp

        void BuildChirp(VisualElement panel)
        {
            var count = Note();
            Add(panel, count, () => count.text = MatchCount(ChirpMatches().Count, "Gender and Language"));

            var voice = Picker(panel, "Voice", () =>
            {
                var language = Actor.language;
                var showLanguage = !LanguageOptions.IsVariant(language);
                var current = Actor.chirp.voiceName ?? "";
                var known = FindChirp(current, ChirpVoices(language));
                var items = ChirpMatches()
                    .OrderBy(v => v.ShortName, StringComparer.Ordinal)
                    .Select(v => new PickerItem(v.Name, ChirpLabel(v, showLanguage), LanguageOptions.VoiceGroups(v.LanguageCode, language), null,
                        Bullets(ChirpFeatures(v))))
                    .ToList();
                if (items.Count == 0) items.Add(PickerItem.Message(NoVoicesMessage("Chirp 3 HD", Actor.gender, language)));
                // A real voice hidden by the filters keeps its normal label.
                return PickerItem.WithCurrent(items, current,
                    known != null ? new PickerItem(current, ChirpLabel(known, true), null, null, Bullets(ChirpFeatures(known))) : null);
            }, "chirp.voiceName", voice =>
            {
                var known = FindChirp(voice, ChirpVoices(Actor.language));
                var language = known?.LanguageCode ?? voice.Substring(0, Math.Max(0, voice.IndexOf("-Chirp3-HD-", StringComparison.Ordinal)));
                Set(("chirp.voiceName", voice), ("chirp.languageCode", language.Length > 0 ? language : Actor.chirp.languageCode));
            });
            Warn(panel, () =>
            {
                if (StaleName(voice) is not { } name) return null;
                var known = FindChirp(Actor.chirp.voiceName, ChirpVoices(Actor.chirp.languageCode));
                if (known == null) return $"‘{name}’ isn't a Chirp 3 HD voice. Picking another voice will remove it from the list.";
                var reasons = new List<string>();
                if (!MatchesGender(known.Gender, Actor.gender)) reasons.Add($"Gender: {Actor.gender}");
                if (!LanguageOptions.Matches(known.LanguageCode, Actor.language)) reasons.Add($"Language: {LanguageOptions.Display(Actor.language)}");
                return ExcludedMessage(known.Name, "voice", reasons);
            });
            Details(panel, () => FindChirp(Actor.chirp.voiceName, ChirpVoices(Actor.chirp.languageCode)) is { } v ? ChirpFeatures(v) : null);
        }

        List<ChirpVoiceCatalog.VoiceInfo> ChirpMatches() =>
            ChirpVoices(Actor.language).Where(v => MatchesGender(v.Gender, Actor.gender)).ToList();

        /// <summary>Every Chirp voice in a variant matching the language filter (the 30 classic names per variant before the list loads).</summary>
        static List<ChirpVoiceCatalog.VoiceInfo> ChirpVoices(string language) =>
            ChirpVoiceCatalog.Languages().Where(c => LanguageOptions.Matches(c, language)).SelectMany(ChirpVoiceCatalog.VoicesFor).ToList();

        static ChirpVoiceCatalog.VoiceInfo FindChirp(string name, IEnumerable<ChirpVoiceCatalog.VoiceInfo> listed) =>
            ChirpVoiceCatalog.Find(name) ?? listed.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

        static string ChirpLabel(ChirpVoiceCatalog.VoiceInfo v, bool showLanguage)
        {
            var label = GeminiVoiceCatalog.ClassicDescriptor(v.ShortName) is { } d ? $"{v.ShortName} · {d}" : v.ShortName;
            return showLanguage ? $"{label} · {v.LanguageCode}" : label;
        }

        /// <summary>The Chirp voice's descriptor, gender and language variant.</summary>
        internal static List<string> ChirpFeatures(ChirpVoiceCatalog.VoiceInfo v)
        {
            var features = new List<string>();
            if (GeminiVoiceCatalog.ClassicDescriptor(v.ShortName) is { } d) features.Add($"{d} voice");
            if (!string.IsNullOrEmpty(v.Gender)) features.Add(Capitalise(v.Gender));
            if (!string.IsNullOrEmpty(v.LanguageCode)) features.Add($"{LanguageOptions.Display(v.LanguageCode)} ({v.LanguageCode})");
            return features;
        }

        /// <summary>
        /// The voice to use after switching Chirp to <paramref name="newLanguage"/>: the same name in the new language
        /// if it exists, else the first voice of the actor's gender, else the first voice.
        /// </summary>
        internal static string RetargetChirp(string currentVoice, string newLanguage, VoiceGender gender,
            IReadOnlyList<ChirpVoiceCatalog.VoiceInfo> voicesInNewLanguage)
        {
            currentVoice ??= "";
            var shortName = currentVoice.Substring(currentVoice.LastIndexOf('-') + 1);
            var sameName = $"{newLanguage}-Chirp3-HD-{shortName}";
            if (voicesInNewLanguage == null || voicesInNewLanguage.Count == 0) return sameName;
            var match = voicesInNewLanguage.FirstOrDefault(v => string.Equals(v.Name, sameName, StringComparison.OrdinalIgnoreCase))
                ?? voicesInNewLanguage.FirstOrDefault(v => MatchesGender(v.Gender, gender))
                ?? voicesInNewLanguage[0];
            return match.Name;
        }

        // ---------------------------------------------------------------- Azure

        void BuildAzure(VisualElement panel)
        {
            var offline = new HelpBox("The Azure voice list loads when an Azure key is set (Project Settings › Text to Speech).",
                HelpBoxMessageType.Info);
            Add(panel, offline, () => offline.style.display = AzureVoiceCatalog.IsLoaded ? DisplayStyle.None : DisplayStyle.Flex);

            var count = Note();
            Add(panel, count, () =>
            {
                count.style.display = AzureVoiceCatalog.IsLoaded ? DisplayStyle.Flex : DisplayStyle.None;
                count.text = MatchCount(AzureMatches().Count, "Gender and Language");
            });

            var voice = Picker(panel, "Voice", () =>
            {
                var current = Actor.azure.voiceName ?? "";
                if (!AzureVoiceCatalog.IsLoaded) return new List<PickerItem> { new(current, current) };
                var language = Actor.language;
                var showLanguage = !LanguageOptions.IsVariant(language);
                var items = AzureMatches()
                    .OrderBy(v => v.DisplayName, StringComparer.Ordinal)
                    .Select(v => new PickerItem(v.ShortName, AzureVoiceLabel(v, showLanguage), LanguageOptions.VoiceGroups(v.Locale, language), null,
                        Bullets(AzureFeatures(v))))
                    .ToList();
                if (items.Count == 0) items.Add(PickerItem.Message(NoVoicesMessage("Azure", Actor.gender, language)));
                var known = AzureVoiceCatalog.Find(current);
                return PickerItem.WithCurrent(items, current,
                    known != null ? new PickerItem(current, AzureVoiceLabel(known, true), null, null, Bullets(AzureFeatures(known))) : null);
            }, "azure.voiceName", voice =>
            {
                var locale = AzureVoiceCatalog.Find(voice)?.Locale ?? Actor.azure.languageCode;
                Set(("azure.voiceName", voice), ("azure.languageCode", locale), ("azure.defaultStyle", SupportedStyle(voice)));
            });
            Warn(panel, () =>
            {
                if (!AzureVoiceCatalog.IsLoaded || StaleName(voice) is not { } name) return null;
                var known = AzureVoiceCatalog.Find(Actor.azure.voiceName);
                if (known == null) return $"‘{name}’ isn't an Azure voice. Picking another voice will remove it from the list.";
                var reasons = new List<string>();
                if (!MatchesGender(known.Gender, Actor.gender)) reasons.Add($"Gender: {Actor.gender}");
                if (!LanguageOptions.Matches(known.Locale, Actor.language)) reasons.Add($"Language: {LanguageOptions.Display(Actor.language)}");
                return ExcludedMessage(string.IsNullOrEmpty(known.DisplayName) ? known.ShortName : known.DisplayName, "voice", reasons);
            });
            Details(panel, () => AzureVoiceCatalog.Find(Actor.azure.voiceName) is { } v ? AzureFeatures(v) : null);
        }

        List<AzureVoiceCatalog.VoiceInfo> AzureMatches() =>
            AzureVoiceCatalog.IsLoaded
                ? AzureVoiceCatalog.Voices.Where(v => LanguageOptions.Matches(v.Locale, Actor.language) && MatchesGender(v.Gender, Actor.gender)).ToList()
                : new List<AzureVoiceCatalog.VoiceInfo>();

        void BuildAzureAdvanced(VisualElement panel)
        {
            Choice(panel, "Default Style", () =>
            {
                var items = new List<PickerItem> { new("", "(none)") };
                var styles = AzureVoiceCatalog.GetCachedStyles(Actor.azure.voiceName);
                if (styles != null) items.AddRange(styles.Select(s => new PickerItem(s, s)));
                return items;
            }, "azure.defaultStyle").tooltip = "The voice's express-as style for every line. Only styles this voice supports are listed.";

            panel.Add(new PropertyField(Prop("azure.styleDegree")));
        }

        static string AzureVoiceLabel(AzureVoiceCatalog.VoiceInfo v, bool showLanguage)
        {
            var name = string.IsNullOrEmpty(v.DisplayName) ? v.ShortName : v.DisplayName;
            var label = v.Styles.Count == 0 ? name : v.Styles.Count == 1 ? $"{name} · 1 style" : $"{name} · {v.Styles.Count} styles";
            return showLanguage ? $"{label} · {v.Locale}" : label;
        }

        /// <summary>The Azure voice's local name, locale, gender, personality, scenarios, styles, roles and pace.</summary>
        internal static List<string> AzureFeatures(AzureVoiceCatalog.VoiceInfo v)
        {
            var features = new List<string>();
            if (!string.IsNullOrEmpty(v.LocalName) && !string.Equals(v.LocalName, v.DisplayName, StringComparison.Ordinal))
                features.Add($"Local name: {v.LocalName}");
            if (!string.IsNullOrEmpty(v.Locale))
                features.Add(string.IsNullOrEmpty(v.LocaleName) ? v.Locale : $"{v.LocaleName} ({v.Locale})");
            var gender = string.IsNullOrEmpty(v.Gender) ? null : Capitalise(v.Gender.ToLowerInvariant());
            if (gender != null) features.Add(string.IsNullOrEmpty(v.VoiceType) ? gender : $"{gender} · {v.VoiceType}");
            if (v.Personalities.Count > 0) features.Add($"Personality: {string.Join(", ", v.Personalities)}");
            if (v.Scenarios.Count > 0) features.Add($"Suited to: {string.Join(", ", v.Scenarios)}");
            if (v.Styles.Count > 0) features.Add($"Styles: {Some(v.Styles, 8)}");
            if (v.Roles.Count > 0) features.Add($"Roles: {Some(v.Roles, 8)}");
            if (v.WordsPerMinute > 0) features.Add($"About {v.WordsPerMinute} words per minute");
            return features;
        }

        static string Some(IReadOnlyList<string> values, int max) =>
            values.Count <= max ? string.Join(", ", values) : string.Join(", ", values.Take(max)) + $" and {values.Count - max} more";

        /// <summary>The actor's Default Style if <paramref name="voice"/> supports it (or its styles aren't known), else "".</summary>
        string SupportedStyle(string voice)
        {
            var styles = AzureVoiceCatalog.GetCachedStyles(voice);
            var style = Actor.azure.defaultStyle ?? "";
            return styles != null && !styles.Contains(style) ? "" : style;
        }

        /// <summary>The first voice in <paramref name="locale"/> of the actor's gender, else the first; null when none.</summary>
        internal static string RetargetAzure(string locale, VoiceGender gender, IEnumerable<AzureVoiceCatalog.VoiceInfo> voices)
        {
            if (voices == null) return null;
            var inLocale = voices.Where(v => string.Equals(v.Locale, locale, StringComparison.OrdinalIgnoreCase)).ToList();
            return (inLocale.FirstOrDefault(v => MatchesGender(v.Gender, gender)) ?? inLocale.FirstOrDefault())?.ShortName;
        }

        // ---------------------------------------------------------------- shared

        /// <summary>Any matches every voice; Male and Female also match voices the service tags neutral.</summary>
        internal static bool MatchesGender(string voiceGender, VoiceGender gender) =>
            gender == VoiceGender.Any || !Enum.IsDefined(typeof(VoiceGender), gender)
            || string.Equals(voiceGender, "neutral", StringComparison.OrdinalIgnoreCase)
            || string.Equals(voiceGender, gender.ToString(), StringComparison.OrdinalIgnoreCase);

        /// <summary>"No female Chirp 3 HD voices for en-GB" (+ <paramref name="suffix"/>).</summary>
        internal static string NoVoicesMessage(string service, VoiceGender gender, string language, string suffix = "")
        {
            var who = gender == VoiceGender.Any ? "" : gender.ToString().ToLowerInvariant() + " ";
            var where = string.IsNullOrEmpty(language) ? "" : $" for {language}";
            return $"No {who}{service} voices{where}{suffix}";
        }

        /// <summary>The features as a tooltip: one "• feature" line each; null when there are none.</summary>
        internal static string Bullets(IReadOnlyList<string> features) =>
            features == null || features.Count == 0 ? null : string.Join("\n", features.Select(f => "• " + f));

        /// <summary>The picked voice's features as a bulleted list under the Voice field (hidden when there are none).</summary>
        void Details(VisualElement parent, Func<List<string>> features)
        {
            var box = new VisualElement { style = { marginLeft = 3, marginRight = 3, marginTop = 2, marginBottom = 4 } };
            Add(parent, box, () =>
            {
                box.Clear();
                var list = features();
                box.style.display = list == null || list.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                if (list == null) return;
                foreach (var feature in list)
                {
                    var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                    row.Add(new Label("•") { style = { width = 12, flexShrink = 0, unityTextAlign = TextAnchor.UpperCenter, opacity = 0.8f } });
                    row.Add(new Label(feature) { style = { flexShrink = 1, flexGrow = 1, whiteSpace = WhiteSpace.Normal, opacity = 0.8f } });
                    box.Add(row);
                }
            });
        }

        // ---------------------------------------------------------------- Sample

        // None of the three services offers a free, pre-recorded sample through its API, so the sample is generated
        // once per (model, voice, markup) into the same folder a Dialogue Line's takes use ({outputDirectory}/{model}/{voice}).
        // Clips are matched on the markup embedded in them (ClipLibrary), so the sample replays any take of that markup and
        // a line can adopt a sample; replaying sends nothing.

        Button m_SampleButton;
        VisualElement m_SampleDiagnostics, m_SampleResult;
        TtsRequest m_SampleRequest;
        CostEstimate m_SampleEstimate;
        string m_SamplePath;
        bool m_SampleGenerating;
        int m_LibraryVersion = -1;

        void BuildSample(VisualElement root)
        {
            root.Add(new Label("Sample") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 8, marginLeft = 3 } });
            var text = new TextField
            {
                multiline = true,
                bindingPath = nameof(VoiceActor.sampleMarkup),
                tooltip = "VOML markup to speak with this voice, as in a Dialogue Line. Each voice and markup is generated once " +
                          "and saved, so playing it again is free. No take is recorded.",
            };
            text.style.minHeight = 40;
            text.style.whiteSpace = WhiteSpace.Normal;
            if (EditorGUIUtility.Load("Fonts/RobotoMono/RobotoMono-Regular.ttf") is Font mono)
                text.style.unityFontDefinition = FontDefinition.FromFont(mono);
            root.Add(text);

            m_SampleDiagnostics = new VisualElement();
            root.Add(m_SampleDiagnostics);
            m_SampleButton = new Button(PlaySample) { style = { marginTop = 4 } };
            root.Add(m_SampleButton);
            m_SampleResult = new VisualElement();
            root.Add(m_SampleResult);

            m_Refreshers.Add(RefreshSample);
        }

        /// <summary>Re-translates the sample markup (no network) and works out where its saved clip lives.</summary>
        void RefreshSample()
        {
            var diagnostics = new List<VomlDiagnostic>();
            var settings = TextToSpeechSettings.Instance;
            m_SampleRequest = TextToSpeechGenerator.BuildRequest(Actor, Actor.defaultBackend, Actor.sampleMarkup, "", settings, diagnostics);
            m_SampleEstimate = TextToSpeechGenerator.EstimateCost(m_SampleRequest, Actor.defaultBackend, Actor.sampleMarkup, settings);
            var saved = m_SampleRequest == null ? null
                : ClipLibrary.FindSample(settings, Actor.defaultBackend, m_SampleRequest.Model, m_SampleRequest.Voice, Actor.sampleMarkup);
            var path = saved?.Path;
            if (path != m_SamplePath && !m_SampleGenerating) m_SampleResult.Clear();
            m_SamplePath = path;
            m_LibraryVersion = ClipLibrary.Version;
            m_SampleDiagnostics.Clear();
            foreach (var d in diagnostics) m_SampleDiagnostics.Add(DialogueLineEditor.HelpBoxFor(d));
        }

        bool SampleSaved => m_SamplePath != null && File.Exists(m_SamplePath);

        bool SamplePlaying => m_SamplePath != null && EditorAudioPreview.Playing is { } clip
                              && AssetDatabase.GetAssetPath(clip) == m_SamplePath;

        void UpdateSampleButton()
        {
            if (m_SampleButton == null || target == null) return;
            var backend = TtsBackendRegistry.Get(Actor.defaultBackend);
            var configured = backend.IsConfigured(out var problem);
            if (m_SampleGenerating)
            {
                m_SampleButton.text = "Generating…";
                m_SampleButton.SetEnabled(false);
            }
            else if (SamplePlaying)
            {
                m_SampleButton.text = "■ Stop";
                m_SampleButton.tooltip = "Stop the sample.";
                m_SampleButton.SetEnabled(true);
            }
            else if (m_SampleRequest == null)
            {
                m_SampleButton.text = "▶ Play sample";
                m_SampleButton.tooltip = "Fix the errors above first.";
                m_SampleButton.SetEnabled(false);
            }
            else if (SampleSaved)
            {
                m_SampleButton.text = "▶ Play sample";
                m_SampleButton.tooltip = $"Play the saved clip for this voice and markup (nothing is sent · $0).\n{m_SamplePath}";
                m_SampleButton.SetEnabled(true);
            }
            else
            {
                var estimate = m_SampleEstimate;
                m_SampleButton.text = estimate != null ? $"▶ Generate & play sample · {estimate.Label}" : "▶ Generate & play sample";
                var model = Models.FirstOrDefault(m => m.Value == ModelValue(Actor)).Label ?? backend.DisplayName;
                m_SampleButton.tooltip = problem ?? $"Send the sample to {model} once, save it, then play it. No take is recorded."
                    + (estimate != null ? $"\n\nEstimated cost {estimate.Label}\n{estimate.breakdown}" : "");
                m_SampleButton.SetEnabled(configured);
            }
        }

        async void PlaySample()
        {
            if (m_SampleGenerating) return;
            if (SamplePlaying)
            {
                EditorAudioPreview.Stop();
                UpdateSampleButton();
                return;
            }

            serializedObject.ApplyModifiedProperties();
            RefreshSample();
            if (m_SampleRequest == null) return;
            m_SampleResult.Clear();

            if (SampleSaved)
            {
                var saved = AssetDatabase.LoadAssetAtPath<AudioClip>(m_SamplePath);
                if (saved == null)
                {
                    AssetDatabase.ImportAsset(m_SamplePath, ImportAssetOptions.ForceSynchronousImport);
                    saved = AssetDatabase.LoadAssetAtPath<AudioClip>(m_SamplePath);
                }
                if (saved != null)
                {
                    EditorAudioPreview.Play(saved);
                    UpdateSampleButton();
                    return;
                }
            }

            var actor = Actor;
            var id = actor.defaultBackend;
            var markup = actor.sampleMarkup;
            var settings = TextToSpeechSettings.Instance;
            var diagnostics = new List<VomlDiagnostic>();
            m_SampleGenerating = true;
            UpdateSampleButton();
            try
            {
                var result = await TextToSpeechGenerator.SynthesizeAsync(actor, id, markup, "", diagnostics, CancellationToken.None);
                if (result != null)
                {
                    EditorAudioPreview.Stop();
                    var created = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
                    var meta = TextToSpeechGenerator.BuildMetadata(id, result, markup, "", actor, null, SavedClip.SampleLineName, created, settings);
                    var clip = ClipStore.SaveTake(result.Wav, id, result.Request.Model, result.Request.Voice, markup, settings, meta);
                    EditorAudioPreview.Play(clip);
                    diagnostics.Add(VomlDiagnostic.Info(
                        $"{result.Request.Model} · {result.Request.Voice}: {clip.length:0.0} s of audio, generated in {result.ElapsedMs / 1000f:0.0} s " +
                        $"and saved for replay · {CostEstimator.Describe(meta.cost)}."));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                diagnostics.Add(VomlDiagnostic.Error($"{e.GetType().Name}: {e.Message}"));
            }
            finally
            {
                m_SampleGenerating = false;
            }

            if (target == null) return;   // the inspector closed while waiting
            RefreshSample();
            foreach (var d in diagnostics) m_SampleResult.Add(DialogueLineEditor.HelpBoxFor(d));
            UpdateSampleButton();
        }
    }
}
