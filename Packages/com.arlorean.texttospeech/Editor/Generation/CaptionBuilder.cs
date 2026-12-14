using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace TextToSpeech.Editor
{
    /// <summary>Turns VOML into caption text and splits it into subtitle-sized segments.</summary>
    public static class CaptionBuilder
    {
        /// <summary>Show &lt;sound name="sigh"/&gt; as "[sigh]" (the closed-caption convention). False drops sounds from captions.</summary>
        public const bool IncludeSounds = true;

        /// <summary>The longest segment before it is split at a clause (",", ";", "—") or, failing that, a space.</summary>
        public const int MaxSegmentLength = 84;

        /// <summary>A sentence end: ".", "!" or "?" followed by space and a capital, digit, quote, bracket or "(".</summary>
        internal static readonly Regex SentenceBreak = new(@"(?<=[.!?？！…])\s+(?=[A-Z0-9""'(\[¿¡])", RegexOptions.Compiled);

        /// <summary>The words as displayed: text, the written form of sub/say-as/phoneme (never the alias or IPA), sounds as [name].</summary>
        public static string PlainText(VomlDocument doc)
        {
            if (doc == null) return "";
            var sb = new StringBuilder();
            Append(sb, doc);
            return TranslatorUtil.CollapseSpaces(sb.ToString());
        }

        /// <summary>Parses <paramref name="markup"/> and returns its caption text, or "" when it has errors.</summary>
        public static string PlainText(string markup)
        {
            var diagnostics = new List<VomlDiagnostic>();
            var doc = VomlParser.Parse(markup ?? "", diagnostics);
            return diagnostics.HasErrors() ? "" : PlainText(doc);
        }

        static void Append(StringBuilder sb, VomlContainer container)
        {
            foreach (var node in container.Children)
            {
                switch (node)
                {
                    case VomlText t: sb.Append(t.Text); break;
                    case VomlSub s: sb.Append(string.IsNullOrEmpty(s.Text) ? s.Alias : s.Text); break;
                    case VomlSayAs a: sb.Append(a.Text); break;
                    case VomlPhoneme p: sb.Append(p.Text); break;
                    case VomlSound sound:
                        if (IncludeSounds && !string.IsNullOrEmpty(sound.Name)) sb.Append(" [").Append(sound.Name).Append("] ");
                        break;
                    case VomlPause: sb.Append(' '); break;
                    case VomlContainer c: Append(sb, c); break;
                }
            }
        }

        /// <summary>Splits caption text at sentence ends, then splits any piece over <see cref="MaxSegmentLength"/> characters.</summary>
        public static List<string> Segments(string text)
        {
            var segments = new List<string>();
            if (string.IsNullOrWhiteSpace(text)) return segments;
            foreach (var part in SentenceBreak.Split(text.Trim()))
            {
                var rest = part.Trim();
                while (rest.Length > MaxSegmentLength)
                {
                    var cut = rest.LastIndexOfAny(new[] { ',', ';', '—' }, MaxSegmentLength - 1);
                    if (cut < MaxSegmentLength / 3) cut = rest.LastIndexOf(' ', MaxSegmentLength - 1) - 1;
                    if (cut < 0) break;
                    segments.Add(rest.Substring(0, cut + 1).Trim());
                    rest = rest.Substring(cut + 1).Trim();
                }
                if (rest.Length > 0) segments.Add(rest);
            }
            return segments;
        }

        /// <summary>The timed captions for a clip: <see cref="Segments"/> of the markup, aligned to the audio's pauses.</summary>
        public static List<CaptionSegment> Build(VomlDocument doc, byte[] wav)
        {
            var segments = Segments(PlainText(doc));
            if (segments.Count == 0) return new List<CaptionSegment>();
            if (WavUtility.TryGetPcm16(wav, out var pcm, out var rate, out var channels))
                return CaptionTimer.Time(segments, Mono(pcm, channels), rate);
            var duration = WavUtility.Duration(wav);
            return CaptionTimer.Proportional(segments, 0, duration);
        }

        static short[] Mono(short[] pcm, int channels)
        {
            if (channels <= 1) return pcm;
            var mono = new short[pcm.Length / channels];
            for (var i = 0; i < mono.Length; i++) mono[i] = pcm[i * channels];
            return mono;
        }
    }

    /// <summary>
    /// Times caption segments from the audio itself, because none of the services return word timings through
    /// the calls we use: segment boundaries snap to silent gaps near where the text proportions put them.
    /// </summary>
    public static class CaptionTimer
    {
        const float k_WindowSec = 0.010f;
        const float k_MinGapSec = 0.120f;
        const float k_SilenceFloorDb = -40f;
        const float k_MedianFraction = 0.1f;
        const float k_SnapFraction = 0.35f;

        /// <summary>
        /// 10 ms RMS windows; silence is below max(−40 dBFS, 10% of the median RMS); gaps are silent runs of 120 ms or more
        /// inside the speech. Each boundary goes to the nearest unused gap centre within ±35% of its segment's length of
        /// the character-proportional position, else stays proportional.
        /// </summary>
        public static List<CaptionSegment> Time(IReadOnlyList<string> segments, short[] pcm, int sampleRate)
        {
            if (segments == null || segments.Count == 0) return new List<CaptionSegment>();
            if (pcm == null || pcm.Length == 0 || sampleRate <= 0) return Proportional(segments, 0, 0);

            var window = Math.Max(1, (int)(sampleRate * k_WindowSec));
            var count = (pcm.Length + window - 1) / window;
            var rms = new float[count];
            for (var w = 0; w < count; w++)
            {
                double sum = 0;
                var start = w * window;
                var end = Math.Min(pcm.Length, start + window);
                for (var i = start; i < end; i++)
                {
                    var s = pcm[i] / 32768.0;
                    sum += s * s;
                }
                rms[w] = (float)Math.Sqrt(sum / Math.Max(1, end - start));
            }

            var sorted = (float[])rms.Clone();
            Array.Sort(sorted);
            var median = sorted[sorted.Length / 2];
            var threshold = Math.Max((float)Math.Pow(10, k_SilenceFloorDb / 20), k_MedianFraction * median);

            int first = -1, last = -1;
            for (var w = 0; w < count; w++)
            {
                if (rms[w] < threshold) continue;
                if (first < 0) first = w;
                last = w;
            }
            var total = pcm.Length / (float)sampleRate;
            if (first < 0) return Proportional(segments, 0, total);

            var speechStart = first * window / (float)sampleRate;
            var speechEnd = Math.Min(total, (last + 1) * window / (float)sampleRate);

            // Silent runs strictly inside the speech.
            var gaps = new List<float>();
            var minWindows = (int)Math.Ceiling(k_MinGapSec / k_WindowSec - 0.001);
            var run = 0;
            for (var w = first; w <= last + 1; w++)
            {
                if (w <= last && rms[w] < threshold) { run++; continue; }
                if (run >= minWindows) gaps.Add((w - run + w) * 0.5f * window / sampleRate);
                run = 0;
            }

            var proportional = Proportional(segments, speechStart, speechEnd);
            var used = new bool[gaps.Count];
            var boundaries = new float[segments.Count - 1];
            var previous = speechStart;
            for (var b = 0; b < boundaries.Length; b++)
            {
                var expected = proportional[b].end;
                var tolerance = k_SnapFraction * (proportional[b].end - proportional[b].start);
                var best = -1;
                for (var g = 0; g < gaps.Count; g++)
                {
                    if (used[g] || gaps[g] <= previous || Math.Abs(gaps[g] - expected) > tolerance) continue;
                    if (best < 0 || Math.Abs(gaps[g] - expected) < Math.Abs(gaps[best] - expected)) best = g;
                }
                if (best >= 0) used[best] = true;
                boundaries[b] = best >= 0 ? gaps[best] : Math.Max(previous, expected);
                previous = boundaries[b];
            }

            var result = new List<CaptionSegment>(segments.Count);
            for (var i = 0; i < segments.Count; i++)
                result.Add(new CaptionSegment(i == 0 ? speechStart : boundaries[i - 1], i == segments.Count - 1 ? speechEnd : boundaries[i], segments[i]));
            return result;
        }

        /// <summary>Splits [start, end] between the segments in proportion to their character counts.</summary>
        public static List<CaptionSegment> Proportional(IReadOnlyList<string> segments, float start, float end)
        {
            var result = new List<CaptionSegment>();
            if (segments == null || segments.Count == 0) return result;
            var total = 0;
            foreach (var s in segments) total += Math.Max(1, s?.Length ?? 0);
            var at = 0;
            for (var i = 0; i < segments.Count; i++)
            {
                var from = start + (end - start) * at / total;
                at += Math.Max(1, segments[i]?.Length ?? 0);
                var to = i == segments.Count - 1 ? end : start + (end - start) * at / total;
                result.Add(new CaptionSegment(from, to, segments[i]));
            }
            return result;
        }
    }
}
