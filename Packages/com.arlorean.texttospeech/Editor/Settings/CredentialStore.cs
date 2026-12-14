using System;
using System.IO;
using UnityEngine;

namespace TextToSpeech.Editor
{
    public enum CredentialSource { None, File, Environment }

    /// <summary>
    /// Per-machine API keys, kept in UserSettings/ (outside Assets/, never in a build).
    /// Environment variables override the file.
    /// </summary>
    public static class CredentialStore
    {
        public const string FilePath = "UserSettings/TextToSpeechCredentials.json";

        [Serializable]
        class Data
        {
            public string geminiApiKey;
            public string googleTtsApiKey;
            public string azureSpeechKey;
        }

        static Data s_Data;

        public static string EnvironmentVariable(TtsBackendId id) => id switch
        {
            TtsBackendId.Gemini => "GEMINI_API_KEY",
            TtsBackendId.ChirpHD => "GOOGLE_TTS_API_KEY",
            TtsBackendId.Azure => "AZURE_SPEECH_KEY",
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };

        public static string GetKey(TtsBackendId id) => GetKey(id, out _);

        public static string GetKey(TtsBackendId id, out CredentialSource source)
        {
            var env = Environment.GetEnvironmentVariable(EnvironmentVariable(id));
            if (!string.IsNullOrWhiteSpace(env)) { source = CredentialSource.Environment; return env.Trim(); }
            var stored = GetStoredKey(id);
            source = string.IsNullOrWhiteSpace(stored) ? CredentialSource.None : CredentialSource.File;
            return source == CredentialSource.None ? null : stored.Trim();
        }

        /// <summary>The key saved in the file, ignoring environment variables.</summary>
        public static string GetStoredKey(TtsBackendId id)
        {
            var d = Load();
            return id switch
            {
                TtsBackendId.Gemini => d.geminiApiKey,
                TtsBackendId.ChirpHD => d.googleTtsApiKey,
                TtsBackendId.Azure => d.azureSpeechKey,
                _ => null,
            };
        }

        public static void SetStoredKey(TtsBackendId id, string key)
        {
            var d = Load();
            switch (id)
            {
                case TtsBackendId.Gemini: d.geminiApiKey = key; break;
                case TtsBackendId.ChirpHD: d.googleTtsApiKey = key; break;
                case TtsBackendId.Azure: d.azureSpeechKey = key; break;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, JsonUtility.ToJson(d, true));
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
    }
}
