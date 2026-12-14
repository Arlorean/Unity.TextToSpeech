using UnityEngine;

namespace TextToSpeech
{
    [CreateAssetMenu(menuName = "Text to Speech/Voice Actor", fileName = "VoiceActor")]
    public class VoiceActor : ScriptableObject
    {
        // Shown as part of the inspector's Model dropdown (with gemini.model): Gemini Flash-Lite TTS by default.
        public TtsBackendId defaultBackend = TtsBackendId.Gemini;

        // Picker filters live here, outside the voice profiles, so changing them never marks lines as changed
        // (the change hash covers only the resolved backend's profile).
        [Tooltip("Filters the voice list. Voices the service tags neutral are listed under both Male and Female.")]
        public VoiceGender gender = VoiceGender.Any;
        [Tooltip("Filters the voice lists of all three services: \"\" = any language, \"en\" = any English, " +
                 "\"en-GB\" = one variant. Picking a variant moves the Chirp 3 HD and Azure voices to it.")]
        public string language = "en-GB";
        public GeminiVoiceFilter geminiFilter = new();

        public GeminiVoiceProfile gemini = new();
        public ChirpVoiceProfile chirp = new();
        public AzureVoiceProfile azure = new();

        // Editor-only preview text for the inspector's Sample player (VOML markup). Not part of any profile, so it never
        // changes a line's hash.
        [TextArea] public string sampleMarkup = "This is a test of my voice. How does it sound?";
    }
}
