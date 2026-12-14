using System;

namespace TextToSpeech
{
    /// <summary>One timed caption of a generated clip: what is said from <see cref="start"/> to <see cref="end"/> seconds.</summary>
    [Serializable]
    public class CaptionSegment
    {
        public float start, end;
        public string text;

        public CaptionSegment() { }

        public CaptionSegment(float start, float end, string text)
        {
            this.start = start;
            this.end = end;
            this.text = text;
        }

        public override string ToString() => $"{start:0.0}–{end:0.0} s  {text}";
    }
}
