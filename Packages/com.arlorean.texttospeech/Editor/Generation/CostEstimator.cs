using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TextToSpeech.Editor
{
    /// <summary>A pre-send estimate; never calls a service.</summary>
    public sealed class CostEstimate
    {
        public double usd;
        public float seconds;
        public int inputTokens, outputTokens, characters;
        public long freeCharsLeft = -1;          // −1 = the service has no character allowance
        public string breakdown;

        /// <summary>"≈ $0.0012".</summary>
        public string Label => "≈ " + CostRecord.FormatUsd(usd);
    }

    /// <summary>
    /// Estimates a request's cost before sending and works out the actual cost afterwards. Gemini bills tokens
    /// (input text, output audio); Chirp 3 HD and Azure bill characters. Rates come from <see cref="TextToSpeechSettings"/>,
    /// and Gemini's audio tokens per second from real takes once there are any (<see cref="UsageTally.GetCalibration"/>).
    /// </summary>
    public static class CostEstimator
    {
        public const int DefaultWordsPerMinute = 150;
        const double k_CharsPerInputToken = 4;
        static readonly CultureInfo k_Inv = CultureInfo.InvariantCulture;

        /// <summary>Speech length: words at <paramref name="wordsPerMinute"/> plus every pause.</summary>
        public static float EstimateSeconds(VomlDocument doc, int wordsPerMinute, TextToSpeechSettings settings)
        {
            if (doc == null) return 0;
            var words = CountWords(CaptionBuilder.PlainText(doc));
            var pausesMs = 0;
            foreach (var node in TranslatorUtil.Descendants(doc))
                if (node is VomlPause p) pausesMs += p.Ms ?? settings.PauseMs(p.Length);
            return words * 60f / Math.Max(1, wordsPerMinute) + pausesMs / 1000f;
        }

        static int CountWords(string text)
        {
            var count = 0;
            var inWord = false;
            foreach (var c in text ?? "")
            {
                var letter = char.IsLetterOrDigit(c);
                if (letter && !inWord) count++;
                inWord = letter || (inWord && (c == '\'' || c == '’' || c == '-'));
            }
            return count;
        }

        /// <summary>Gemini's output tokens per second for a model: calibrated from real takes when any exist, else the setting.</summary>
        public static double TokensPerSecond(string model, TextToSpeechSettings settings, out bool calibrated)
        {
            var c = UsageTally.GetCalibration(model);
            calibrated = c != null;
            return calibrated ? c.TokensPerSecond : settings.geminiOutputTokensPerSecond;
        }

        public static double UsdPerMillionChars(TtsBackendId id, TextToSpeechSettings settings) =>
            id == TtsBackendId.Azure ? settings.azureUsdPerMillionChars : settings.chirpUsdPerMillionChars;

        static int InputTokens(TtsRequest request) =>
            string.IsNullOrEmpty(request?.Body) ? 0
            : (int)Math.Ceiling(UsageTally.CountCharacters(TtsBackendId.Gemini, request) / k_CharsPerInputToken);

        /// <summary>
        /// The estimated cost of sending <paramref name="request"/>. <paramref name="wordsPerMinute"/> is the voice's own
        /// rate when known (Azure lists one per voice), else 150.
        /// </summary>
        public static CostEstimate Estimate(TtsRequest request, TtsBackendId id, VomlDocument doc, int? wordsPerMinute, TextToSpeechSettings settings)
        {
            var wpm = wordsPerMinute is > 0 ? wordsPerMinute.Value : DefaultWordsPerMinute;
            var e = new CostEstimate { seconds = EstimateSeconds(doc, wpm, settings) };
            var sb = new StringBuilder();
            sb.Append($"≈ {e.seconds.ToString("0.0", k_Inv)} s of speech ({wpm} words a minute, pauses included)\n");

            if (id == TtsBackendId.Gemini)
            {
                var price = settings.GeminiPrice(request?.Model);
                var tps = TokensPerSecond(request?.Model, settings, out var calibrated);
                e.inputTokens = request == null ? 0 : InputTokens(request);
                e.outputTokens = (int)Math.Ceiling(e.seconds * tps);
                e.usd = (e.inputTokens * price.inputUsdPerMillionTokens + e.outputTokens * price.outputUsdPerMillionTokens) / 1e6;
                sb.Append($"Input ≈ {e.inputTokens:N0} tokens × ${Rate(price.inputUsdPerMillionTokens)}/1M\n");
                sb.Append($"Output ≈ {e.outputTokens:N0} audio tokens ({tps.ToString("0.#", k_Inv)}/s{(calibrated ? ", measured" : "")}) × ${Rate(price.outputUsdPerMillionTokens)}/1M");
            }
            else
            {
                var rate = UsdPerMillionChars(id, settings);
                e.characters = request == null ? 0 : UsageTally.CountCharacters(id, request);
                e.usd = e.characters * rate / 1e6;
                e.freeCharsLeft = Math.Max(0, UsageTally.FreeAllowance(id) - UsageTally.Get(id));
                sb.Append($"{e.characters:N0} billed characters (SSML included) × ${Rate(rate)}/1M\n");
                sb.Append($"Free this month: {e.freeCharsLeft:N0} characters left");
                if (e.freeCharsLeft >= e.characters) sb.Append(" (so this one is likely free)");
            }
            sb.Append($"\nPrices: {settings.PricingNote(id)}");
            e.breakdown = sb.ToString();
            return e;
        }

        /// <summary>
        /// The cost of a finished request. Gemini with usage counts is "billed"; without them it is "derived" from the clip
        /// length. Chirp and Azure are billed by character, counted by the services' documented rules.
        /// </summary>
        public static CostRecord Actual(TtsResult result, TtsBackendId id, float clipSeconds, TextToSpeechSettings settings)
        {
            var record = new CostRecord();
            var request = result?.Request;
            if (id == TtsBackendId.Gemini)
            {
                var model = request?.Model;
                var price = settings.GeminiPrice(model);
                record.inputUsdPerMillionTokens = price.inputUsdPerMillionTokens;
                record.outputUsdPerMillionTokens = price.outputUsdPerMillionTokens;
                record.outputTokensPerSecond = TokensPerSecond(model, settings, out _);
                if (result?.OutputTokens is int billedOut)
                {
                    record.basis = CostRecord.Billed;
                    record.outputTokens = billedOut;
                    record.inputTokens = result.InputTokens ?? (request == null ? 0 : InputTokens(request));
                    if (clipSeconds > 0) record.outputTokensPerSecond = billedOut / clipSeconds;
                }
                else
                {
                    record.basis = CostRecord.Derived;
                    record.outputTokens = (int)Math.Ceiling(clipSeconds * record.outputTokensPerSecond);
                    record.inputTokens = request == null ? 0 : InputTokens(request);
                }
                record.usd = (record.inputTokens * price.inputUsdPerMillionTokens + record.outputTokens * price.outputUsdPerMillionTokens) / 1e6;
                return record;
            }

            record.usdPerMillionCharacters = UsdPerMillionChars(id, settings);
            if (request == null) return record;   // unknown
            record.basis = CostRecord.Billed;
            record.characters = UsageTally.CountCharacters(id, request);
            record.usd = record.characters * record.usdPerMillionCharacters / 1e6;
            return record;
        }

        /// <summary>A cost for an existing clip without its request (backfill): Gemini from the clip length, others from a rebuilt request.</summary>
        public static CostRecord Derived(TtsBackendId id, string model, TtsRequest rebuilt, float clipSeconds, TextToSpeechSettings settings)
        {
            if (id != TtsBackendId.Gemini && rebuilt == null) return new CostRecord();
            var request = rebuilt ?? new TtsRequest();
            if (!string.IsNullOrEmpty(model)) request.Model = model;   // the model that made the clip, not the actor's current one
            var record = Actual(new TtsResult { Request = request }, id, clipSeconds, settings);
            record.basis = CostRecord.Derived;
            return record;
        }

        static string Rate(double usdPerMillion) => usdPerMillion.ToString("0.##", k_Inv);

        /// <summary>One line for a result message: "$0.0011 billed · 36 audio tokens" or "$0.0012 billed · 410 characters".</summary>
        public static string Describe(CostRecord cost)
        {
            if (cost == null || !cost.IsKnown) return "cost unknown";
            var detail = cost.outputTokens > 0 ? $"{cost.outputTokens:N0} audio tokens" : $"{cost.characters:N0} characters";
            return $"{cost.Summary} · {detail}";
        }

        /// <summary>Totals for a batch.</summary>
        public static double Sum(IEnumerable<double> usd)
        {
            double total = 0;
            foreach (var u in usd) if (u > 0) total += u;
            return total;
        }
    }
}
