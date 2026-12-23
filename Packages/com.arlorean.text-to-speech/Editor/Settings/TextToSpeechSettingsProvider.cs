using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace TextToSpeech.Editor
{
    /// <summary>Project Settings › Text to Speech: API keys, connection tests and the shared settings asset.</summary>
    sealed class TextToSpeechSettingsProvider : SettingsProvider
    {
        SerializedObject m_Settings;
        const float LabelWidth = 200;

        TextToSpeechSettingsProvider() : base("Project/Text to Speech", SettingsScope.Project)
        {
            keywords = new HashSet<string> { "Voice", "TTS", "Gemini", "Chirp", "Azure", "API key", "Dialogue" };
        }

        [SettingsProvider]
        static SettingsProvider Create() => new TextToSpeechSettingsProvider();

        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            m_Settings = new SerializedObject(TextToSpeechSettings.Instance);

            var page = new ScrollView { style = { flexGrow = 1, paddingLeft = 10, paddingRight = 4 } };
            page.Add(new Label(label) { style = { fontSize = 19, unityFontStyleAndWeight = FontStyle.Bold, marginTop = 2, marginBottom = 10 } });
            page.Add(new Label("API keys") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginLeft = 3 } });
            page.Add(new HelpBox($"Keys are kept in {CredentialStore.Location}. They are never in Assets/ or a build.", HelpBoxMessageType.None));
            foreach (var backend in TtsBackendRegistry.All) page.Add(new ApiKeyRow(backend, LabelWidth));
            page.Add(new IMGUIContainer(DrawSettings));
            rootElement.Add(page);
        }

        void DrawSettings()
        {
            EditorGUIUtility.labelWidth = LabelWidth;
            if (m_Settings == null || m_Settings.targetObject == null) m_Settings = new SerializedObject(TextToSpeechSettings.Instance);

            VoiceListsRow();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Project settings", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Asset", AssetDatabase.GetAssetPath(m_Settings.targetObject), EditorStyles.miniLabel);
            m_Settings.Update();
            var prop = m_Settings.GetIterator();
            prop.NextVisible(true);   // skip m_Script
            while (prop.NextVisible(false)) EditorGUILayout.PropertyField(prop, true);
            m_Settings.ApplyModifiedProperties();

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Gemini calibration", EditorStyles.boldLabel);
            foreach (var price in TextToSpeechSettings.Instance.geminiPrices)
            {
                if (price == null || string.IsNullOrEmpty(price.model)) continue;
                var c = UsageTally.GetCalibration(price.model);
                EditorGUILayout.LabelField(price.model, c == null
                    ? $"no takes yet · using {TextToSpeechSettings.Instance.geminiOutputTokensPerSecond:0.#} tokens/s"
                    : $"{c.TokensPerSecond:0.0} tokens/s measured over {c.takes} take{(c.takes == 1 ? "" : "s")} ({c.seconds:0.0} s)",
                    EditorStyles.miniLabel);
            }
        }

        bool m_RefreshingVoices;
        (MessageType type, string text)? m_VoiceListStatus;

        void VoiceListsRow()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Voice lists", VoiceListCounts(), EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(m_RefreshingVoices))
            {
                if (GUILayout.Button(m_RefreshingVoices ? "Refreshing…" : "Refresh voice lists", GUILayout.Width(140)))
                    RefreshVoiceLists();
            }
            EditorGUILayout.EndHorizontal();
            if (m_VoiceListStatus is { } status) EditorGUILayout.HelpBox(status.text, status.type);
        }

        static string VoiceListCounts()
        {
            string Count(bool loaded, int n) => loaded ? n.ToString("N0") : "not loaded";
            var gemini = Count(GeminiVoiceCatalog.IsLoaded, GeminiVoiceCatalog.IsLoaded ? GeminiVoiceCatalog.Voices.Count : 0);
            var cached = GeminiVoiceCatalog.FetchedUtc is { } t ? $" (fetched {t.ToLocalTime():d MMM HH:mm})" : "";
            return $"Gemini {gemini}{cached} · Chirp {Count(ChirpVoiceCatalog.IsLoaded, ChirpVoiceCatalog.Voices?.Count ?? 0)}"
                   + $" · Azure {Count(AzureVoiceCatalog.IsLoaded, AzureVoiceCatalog.Voices?.Count ?? 0)}";
        }

        /// <summary>Refetches every configured service's voice list, bypassing the Gemini disk cache.</summary>
        async void RefreshVoiceLists()
        {
            m_RefreshingVoices = true;
            m_VoiceListStatus = null;
            var problems = new List<string>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            async System.Threading.Tasks.Task Load(TtsBackendId id, Func<System.Threading.Tasks.Task> load)
            {
                if (!TtsBackendRegistry.Get(id).IsConfigured(out _)) return;
                try { await load(); }
                catch (OperationCanceledException) { problems.Add($"{TtsBackendRegistry.Get(id).DisplayName}: timed out."); }
                catch (Exception e) { problems.Add(e.Message); }
            }
            try
            {
                await System.Threading.Tasks.Task.WhenAll(
                    Load(TtsBackendId.Gemini, () => GeminiVoiceCatalog.LoadAsync(cts.Token, forceReload: true)),
                    Load(TtsBackendId.ChirpHD, () => ChirpVoiceCatalog.LoadAsync(cts.Token, forceReload: true)),
                    Load(TtsBackendId.Azure, () => AzureVoiceCatalog.LoadAsync(cts.Token, forceReload: true)));
                m_VoiceListStatus = problems.Count == 0
                    ? (MessageType.Info, "Voice lists refreshed: " + VoiceListCounts())
                    : (MessageType.Warning, string.Join("\n", problems));
            }
            finally
            {
                m_RefreshingVoices = false;
                Repaint();
            }
        }
    }
}
