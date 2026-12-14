using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TextToSpeech.Editor
{
    [Serializable]
    public class GeminiModelPrice
    {
        public string model;
        public double inputUsdPerMillionTokens;
        public double outputUsdPerMillionTokens;
    }

    /// <summary>
    /// Project-wide, version-controlled settings. API keys are deliberately not stored here
    /// (see <see cref="CredentialStore"/>).
    /// </summary>
    public class TextToSpeechSettings : ScriptableObject
    {
        public const string DefaultAssetPath = "Assets/Settings/TextToSpeechSettings.asset";

        [Tooltip("Must be under Assets/ so clips import as AudioClips.")]
        public string outputDirectory = "Assets/Audio/TextToSpeech/Generated";

        [Header("Gemini")]
        public string geminiEndpoint = "https://generativelanguage.googleapis.com/v1beta/interactions";
        [Tooltip("Gemini's voice library list (paged). Cached in Library/TextToSpeech for 7 days.")]
        public string geminiVoicesEndpoint = "https://generativelanguage.googleapis.com/v1beta/voices";

        [Header("Chirp 3 HD")]
        public string chirpEndpoint = "https://texttospeech.googleapis.com/v1/text:synthesize";
        [Tooltip("Google Cloud TTS voice list; only the Chirp3-HD voices are used.")]
        public string chirpVoicesEndpoint = "https://texttospeech.googleapis.com/v1/voices";
        [Tooltip("Stand-in for <emph>, which Chirp lacks.")]
        public string chirpEmphasisVolume = "+2dB";

        [Header("Azure")]
        public string azureRegion = "uksouth";
        [Tooltip("Use the Chirp-style <prosody volume> fallback for <emph> if a voice ignores <emphasis>.")]
        public bool azureEmphasisAsProsody;

        [Header("Pauses (SSML backends)")]
        public int pauseShortMs = 250;
        public int pauseMediumMs = 500;
        public int pauseLongMs = 1000;

        [Header("Pricing (USD, editable)")]
        [Tooltip("Gemini list prices per 1M tokens, Standard tier. These are the promotional rates to 31 Dec 2026; Google lists " +
                 "$1.00 in / $18 (Flash) / $12 (Flash-Lite) out from 1 Jan 2027.")]
        public List<GeminiModelPrice> geminiPrices = new()
        {
            new GeminiModelPrice { model = "gemini-3.8-flash-tts", inputUsdPerMillionTokens = 0.50, outputUsdPerMillionTokens = 9.00 },
            new GeminiModelPrice { model = "gemini-3.8-flash-lite-tts", inputUsdPerMillionTokens = 0.50, outputUsdPerMillionTokens = 6.00 },
        };
        [Tooltip("Audio tokens per second of Gemini output, used until real takes calibrate it (UserSettings/TextToSpeechUsage.json). " +
                 "Measured 25 on 2026-11-09 (36 tokens for 1.44 s), matching AI Studio's figure.")]
        public double geminiOutputTokensPerSecond = 25;
        [Tooltip("Chirp 3 HD list price per 1M characters (Google Cloud TTS pricing page, 2026-11-09). The first 1M a month are free.")]
        public double chirpUsdPerMillionChars = 30;
        [Tooltip("Azure neural TTS list price per 1M characters. Unverified: Microsoft's page hides the figure and third parties " +
                 "quote $15–16. The first 0.5M a month are free on the F0 tier.")]
        public double azureUsdPerMillionChars = 15;
        [Tooltip("Recorded with every Gemini cost so old records stay interpretable.")]
        public string geminiPricingNote = "promo rates to 2026-12-31 · checked 2026-11-09";
        [Tooltip("Recorded with every Chirp 3 HD cost.")]
        public string chirpPricingNote = "list price · checked 2026-11-09";
        [Tooltip("Recorded with every Azure cost.")]
        public string azurePricingNote = "unverified · checked 2026-11-09";

        /// <summary>The pricing note for one service's costs.</summary>
        public string PricingNote(TtsBackendId id) => id switch
        {
            TtsBackendId.ChirpHD => chirpPricingNote,
            TtsBackendId.Azure => azurePricingNote,
            _ => geminiPricingNote,
        };

        [Header("Clip import")]
        public AudioClipLoadType importLoadType = AudioClipLoadType.DecompressOnLoad;
        public bool importForceToMono = true;
        public AudioCompressionFormat importCompressionFormat = AudioCompressionFormat.PCM;

        public string AzureEndpoint => $"https://{azureRegion}.tts.speech.microsoft.com/cognitiveservices/v1";
        public string AzureVoicesListEndpoint => $"https://{azureRegion}.tts.speech.microsoft.com/cognitiveservices/voices/list";

        public int PauseMs(PauseLength length) => length switch
        {
            PauseLength.Short => pauseShortMs,
            PauseLength.Long => pauseLongMs,
            _ => pauseMediumMs,
        };

        /// <summary>The price row for a Gemini model; an unlisted model uses the most expensive row (estimates err high).</summary>
        public GeminiModelPrice GeminiPrice(string model)
        {
            GeminiModelPrice highest = null;
            foreach (var p in geminiPrices)
            {
                if (p == null) continue;
                if (p.model == model) return p;
                if (highest == null || p.outputUsdPerMillionTokens > highest.outputUsdPerMillionTokens) highest = p;
            }
            return highest ?? new GeminiModelPrice { model = model };
        }

        static TextToSpeechSettings s_Instance;

        /// <summary>Finds the project's settings asset, creating it on first use.</summary>
        public static TextToSpeechSettings Instance
        {
            get
            {
                if (s_Instance != null) return s_Instance;
                foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(TextToSpeechSettings)))
                {
                    s_Instance = AssetDatabase.LoadAssetAtPath<TextToSpeechSettings>(AssetDatabase.GUIDToAssetPath(guid));
                    if (s_Instance != null) return s_Instance;
                }
                s_Instance = CreateInstance<TextToSpeechSettings>();
                AssetUtility.EnsureFolder(System.IO.Path.GetDirectoryName(DefaultAssetPath));
                AssetDatabase.CreateAsset(s_Instance, DefaultAssetPath);
                AssetDatabase.SaveAssets();
                return s_Instance;
            }
        }
    }
}
