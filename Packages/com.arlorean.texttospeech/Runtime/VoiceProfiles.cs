using System;
using UnityEngine;

namespace TextToSpeech
{
    [Serializable]
    public class GeminiVoiceProfile
    {
        public string model = "gemini-3.8-flash-lite-tts";   // or gemini-3.8-flash-tts
        public string voice = "Kore";                    // voice library id, e.g. "kore" or "en-us-sami" (case-insensitive)
        [Tooltip("Natural-language description of how this voice should sound, e.g. 'gravelly, weary veteran'. " +
                 "Gemini TTS is driven by a language model: this text is sent with every line as a speaking-style " +
                 "instruction and the model interprets it freely. Gemini only — Chirp 3 HD and Azure ignore it.")]
        [TextArea] public string baseStyle;
    }

    /// <summary>
    /// The Gemini voice picker's filters (AI Studio's Pitch, Style and Use case, plus Accent). Language is shared
    /// by all three services and lives on <see cref="VoiceActor.language"/>. Kept on the actor, not in
    /// <see cref="GeminiVoiceProfile"/>, so they never change a line's hash. "" means Any.
    /// </summary>
    [Serializable]
    public class GeminiVoiceFilter
    {
        public string pitch = "";
        public string style = "";
        public string useCase = "";
        public string accent = "";
    }

    [Serializable]
    public class ChirpVoiceProfile
    {
        public string languageCode = "en-GB";
        public string voiceName = "en-GB-Chirp3-HD-Charon";
        [Range(0.25f, 2f)] public float speakingRate = 1f;
    }

    [Serializable]
    public class AzureVoiceProfile
    {
        public string languageCode = "en-GB";
        public string voiceName = "en-GB-RyanNeural";
        public string defaultStyle;                      // optional express-as style
        [Range(0.01f, 2f)] public float styleDegree = 1f;
    }
}
