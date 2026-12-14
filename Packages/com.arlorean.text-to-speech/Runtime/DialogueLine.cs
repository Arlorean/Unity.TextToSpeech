using System.Collections.Generic;
using UnityEngine;

namespace TextToSpeech
{
    [CreateAssetMenu(menuName = "Text to Speech/Dialogue Line", fileName = "DialogueLine")]
    public class DialogueLine : ScriptableObject
    {
        public VoiceActor actor;
        [TextArea(3, 10)] public string markup;
        [Tooltip("Natural-language acting note for this line, e.g. 'tired, bitter'. Gemini's language model reads it as a " +
                 "speaking-style instruction (added after the actor's Base Style). Azure uses it only if it is a single " +
                 "style name the voice supports (e.g. 'cheerful'); Chirp 3 HD ignores it.")]
        [TextArea] public string direction;          // whole-line acting note
        public AudioClip currentClip;                // what the game plays
        public List<GeneratedTake> takes = new();    // every generation, newest last

        static readonly CaptionSegment[] k_NoCaptions = new CaptionSegment[0];

        /// <summary>The timed captions of the take that <see cref="currentClip"/> came from, or an empty list.</summary>
        public IReadOnlyList<CaptionSegment> CurrentCaptions
        {
            get
            {
                if (currentClip == null || takes == null) return k_NoCaptions;
                for (var i = takes.Count - 1; i >= 0; i--)
                    if (takes[i].clip == currentClip) return (IReadOnlyList<CaptionSegment>)takes[i].captions ?? k_NoCaptions;
                return k_NoCaptions;
            }
        }

        /// <summary>The current caption at <paramref name="time"/> seconds into <see cref="currentClip"/>, or null between captions.</summary>
        public CaptionSegment CaptionAt(float time)
        {
            foreach (var c in CurrentCaptions)
                if (time >= c.start && time < c.end) return c;
            return null;
        }

        /// <summary>The backend this line generates with: always the actor's, or Gemini when no actor is set.</summary>
        public TtsBackendId ResolvedBackend => actor != null ? actor.defaultBackend : TtsBackendId.Gemini;
    }
}
