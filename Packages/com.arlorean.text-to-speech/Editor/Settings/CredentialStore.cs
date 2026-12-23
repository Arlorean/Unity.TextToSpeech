using System;
#if !UNITY_EDITOR_WIN
using System.IO;
using UnityEngine;
#endif

namespace TextToSpeech.Editor
{
    /// <summary>
    /// The services' API keys. On Windows they are in Windows Credential Manager, entered once and shared by every
    /// Unity project on the machine. Elsewhere they are in the project's UserSettings folder.
    /// </summary>
    public static class CredentialStore
    {
#if UNITY_EDITOR_WIN
        /// <summary>Where the keys are kept, in words for the settings page.</summary>
        public const string Location = "Windows Credential Manager, shared by every Unity project on this computer";

        /// <summary>The name a service's key has in Credential Manager.</summary>
        /// <param name="id">The service.</param>
        public static string TargetOf(TtsBackendId id) => "com.arlorean.text-to-speech/" + id switch
        {
            TtsBackendId.Gemini => "gemini-api-key",
            TtsBackendId.ChirpHD => "google-tts-api-key",
            TtsBackendId.Azure => "azure-speech-key",
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };

        static string Read(TtsBackendId id) => WindowsCredentialStore.Get(TargetOf(id));

        static void Write(TtsBackendId id, string key)
        {
            if (key.Length == 0) WindowsCredentialStore.Delete(TargetOf(id));
            else WindowsCredentialStore.Set(TargetOf(id), key);
        }
#else
        const string FilePath = "UserSettings/TextToSpeechCredentials.json";

        /// <summary>Where the keys are kept, in words for the settings page.</summary>
        public const string Location = FilePath + ", for this project only";

        [Serializable]
        class Data
        {
            public string geminiApiKey;
            public string googleTtsApiKey;
            public string azureSpeechKey;
        }

        static Data s_Data;

        static string Read(TtsBackendId id)
        {
            var data = Load();
            return id switch
            {
                TtsBackendId.Gemini => data.geminiApiKey,
                TtsBackendId.ChirpHD => data.googleTtsApiKey,
                TtsBackendId.Azure => data.azureSpeechKey,
                _ => throw new ArgumentOutOfRangeException(nameof(id)),
            };
        }

        static void Write(TtsBackendId id, string key)
        {
            var data = Load();
            switch (id)
            {
                case TtsBackendId.Gemini: data.geminiApiKey = key; break;
                case TtsBackendId.ChirpHD: data.googleTtsApiKey = key; break;
                case TtsBackendId.Azure: data.azureSpeechKey = key; break;
                default: throw new ArgumentOutOfRangeException(nameof(id));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, JsonUtility.ToJson(data, true));
        }

        static Data Load()
        {
            if (s_Data != null) return s_Data;
            s_Data = new Data();
            if (File.Exists(FilePath))
            {
                try { JsonUtility.FromJsonOverwrite(File.ReadAllText(FilePath), s_Data); }
                catch (Exception e) { Debug.LogWarning($"Text to Speech: could not read {FilePath}: {e.Message}"); }
            }
            return s_Data;
        }
#endif

        /// <summary>One service's API key.</summary>
        /// <param name="id">The service.</param>
        /// <returns>The key, or null when none is saved.</returns>
        public static string GetKey(TtsBackendId id)
        {
            var key = Read(id)?.Trim();
            return string.IsNullOrEmpty(key) ? null : key;
        }

        /// <summary>Saves one service's API key, or removes it.</summary>
        /// <param name="id">The service.</param>
        /// <param name="key">The key; null or blank removes the one saved.</param>
        /// <exception cref="System.ComponentModel.Win32Exception">Windows refused to save or remove it.</exception>
        public static void SetKey(TtsBackendId id, string key) => Write(id, key?.Trim() ?? "");
    }
}
