using System;
using System.Globalization;
using System.Threading;
using UnityEngine.UIElements;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// One service's API key on the settings page: a masked field, Save, a connection test and the month's usage.
    /// </summary>
    /// <remarks>
    /// UI Toolkit rather than IMGUI: IMGUI's password field finds the clicked character from the widths of the
    /// hidden text, so the caret lands away from the pointer.
    /// </remarks>
    sealed class ApiKeyRow : VisualElement
    {
        const int RefreshMs = 500;
        const int TestTimeoutSeconds = 20;

        readonly ITtsBackend m_Backend;
        readonly TextField m_Field;
        readonly Button m_Save;
        readonly Button m_Test;
        readonly Label m_Usage;
        readonly HelpBox m_Status;
        string m_Saved = "";
        bool m_Testing;

        /// <summary>Makes the row, showing the key already saved.</summary>
        /// <param name="backend">The service the key is for.</param>
        /// <param name="labelWidth">The width of the label column, in pixels.</param>
        public ApiKeyRow(ITtsBackend backend, float labelWidth)
        {
            m_Backend = backend;
            var line = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            m_Field = new TextField(backend.DisplayName) { isPasswordField = true, maskChar = '•', style = { flexGrow = 1, flexShrink = 1 } };
            m_Field.labelElement.style.minWidth = labelWidth;
            m_Field.labelElement.style.width = labelWidth;
            m_Field.RegisterValueChangedCallback(_ => UpdateButtons());
            m_Save = new Button(Save) { text = "Save", style = { width = 60 } };
            m_Test = new Button(TestConnection) { style = { width = 120 } };
            line.Add(m_Field);
            line.Add(m_Save);
            line.Add(m_Test);
            Add(line);

            m_Status = new HelpBox { style = { display = DisplayStyle.None } };
            Add(m_Status);
            m_Usage = new Label { style = { marginLeft = labelWidth + 6, marginBottom = 6, fontSize = 10 } };
            Add(m_Usage);

            Refresh();
            schedule.Execute(Refresh).Every(RefreshMs);
        }

        bool IsUnsaved => m_Field.value.Trim() != m_Saved;

        /// <summary>Takes up a key saved elsewhere, unless this field holds one that has not been saved.</summary>
        void Refresh()
        {
            var saved = CredentialStore.GetKey(m_Backend.Id) ?? "";
            if (saved != m_Saved)
            {
                var wasUnsaved = IsUnsaved;
                m_Saved = saved;
                if (!wasUnsaved) m_Field.SetValueWithoutNotify(saved);
            }
            m_Usage.text = UsageText(m_Backend.Id);
            UpdateButtons();
        }

        void UpdateButtons()
        {
            m_Save.SetEnabled(IsUnsaved);
            m_Test.SetEnabled(!m_Testing && m_Saved.Length > 0);
            m_Test.text = m_Testing ? "Testing…" : "Test connection";
        }

        void Save()
        {
            try
            {
                CredentialStore.SetKey(m_Backend.Id, m_Field.value);
                m_Status.style.display = DisplayStyle.None;
            }
            catch (Exception e)
            {
                Show(HelpBoxMessageType.Error, e.Message);
            }
            Refresh();
        }

        async void TestConnection()
        {
            m_Testing = true;
            m_Status.style.display = DisplayStyle.None;
            UpdateButtons();
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(TestTimeoutSeconds));
                Show(HelpBoxMessageType.Info, await m_Backend.TestConnectionAsync(cts.Token));
            }
            catch (OperationCanceledException)
            {
                Show(HelpBoxMessageType.Error, $"{m_Backend.DisplayName}: timed out.");
            }
            catch (Exception e)
            {
                Show(HelpBoxMessageType.Error, e.Message);
            }
            finally
            {
                m_Testing = false;
                UpdateButtons();
            }
        }

        void Show(HelpBoxMessageType type, string message)
        {
            m_Status.messageType = type;
            m_Status.text = message;
            m_Status.style.display = DisplayStyle.Flex;
        }

        static string UsageText(TtsBackendId id)
        {
            var used = UsageTally.Get(id);
            var free = UsageTally.FreeAllowance(id);
            var month = DateTime.Now.ToString("MMMM", CultureInfo.CurrentCulture);
            return free == 0
                ? $"{month}: {used:N0} characters (free tier, rate-limited)"
                : $"{month}: {used:N0} / {free:N0} free characters ({100.0 * used / free:0.#}%)";
        }
    }
}
