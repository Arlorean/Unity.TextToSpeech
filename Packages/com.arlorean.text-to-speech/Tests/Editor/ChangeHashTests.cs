using NUnit.Framework;
using UnityEngine;
using TextToSpeech.Editor;

namespace TextToSpeech.Tests
{
    public class ChangeHashTests
    {
        VoiceActor m_Actor;
        DialogueLine m_Line;

        [SetUp]
        public void SetUp()
        {
            m_Actor = ScriptableObject.CreateInstance<VoiceActor>();
            m_Line = ScriptableObject.CreateInstance<DialogueLine>();
            m_Line.actor = m_Actor;
            m_Line.markup = "We hold the line.";
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(m_Line);
            Object.DestroyImmediate(m_Actor);
        }

        [TestCase(TtsBackendId.Gemini)]
        [TestCase(TtsBackendId.ChirpHD)]
        [TestCase(TtsBackendId.Azure)]
        public void ChangeHash_IgnoresGenderLanguageAndGeminiFilter(TtsBackendId backend)
        {
            m_Actor.defaultBackend = backend;
            var before = TextToSpeechGenerator.ComputeChangeHash(m_Line);

            m_Actor.gender = VoiceGender.Female;
            m_Actor.geminiFilter.pitch = "low";
            m_Actor.language = "";
            m_Actor.geminiFilter.accent = "Winchester English";

            Assert.That(TextToSpeechGenerator.ComputeChangeHash(m_Line), Is.EqualTo(before));
        }

        [Test]
        public void ChangeHash_StillTracksTheVoice()
        {
            var before = TextToSpeechGenerator.ComputeChangeHash(m_Line);
            m_Actor.gemini.voice = "en-us-sami";
            Assert.That(TextToSpeechGenerator.ComputeChangeHash(m_Line), Is.Not.EqualTo(before));
        }
    }
}
