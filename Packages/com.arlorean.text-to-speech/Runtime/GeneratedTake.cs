using System;
using System.Collections.Generic;
using UnityEngine;

namespace TextToSpeech
{
    [Serializable]
    public class GeneratedTake
    {
        public AudioClip clip;
        public TtsBackendId backend;
        public string model, voice;      // what actually produced it
        public string changeHash;        // hash of everything that went into the request
        [TextArea] public string markupSnapshot, directionSnapshot;
        public string createdUtc;        // ISO 8601

        [Tooltip("Timed captions for subtitles, also embedded in the clip's WAV file.")]
        public List<CaptionSegment> captions = new();

        [Tooltip("What the take cost in US dollars; −1 when unknown.")]
        public double costUsd = -1;
        [Tooltip("billed (the service's own counts), derived (from the clip length or request) or unknown.")]
        public string costBasis;
        public int inputTokens, outputTokens, billedCharacters;
    }
}
