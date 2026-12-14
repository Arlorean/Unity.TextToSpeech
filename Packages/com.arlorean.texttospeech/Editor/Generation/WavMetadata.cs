using System;
using System.Collections.Generic;
using System.Globalization;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// What a generated clip says and how it was made. Stored as JSON in the WAV's own "vomd" chunk
    /// (see <see cref="WavUtility.WithMetadata"/>), which is the authoritative record; the LIST/INFO and cue
    /// chunks written beside it are copies for other tools.
    /// </summary>
    public sealed class WavMetadata
    {
        public const int CurrentVersion = 1;

        public int version = CurrentVersion;
        public string backend, model, voice;
        public string actorName, actorGuid, lineName, lineGuid;
        public string markup, direction;
        public string createdUtc;           // ISO 8601
        public float durationSec;
        public List<CaptionSegment> captions = new();
        public CostRecord cost;             // null when unknown

        /// <summary>The whole caption: every segment's text joined by spaces.</summary>
        public string CaptionText
        {
            get
            {
                var parts = new List<string>();
                foreach (var c in captions)
                    if (!string.IsNullOrEmpty(c.text)) parts.Add(c.text);
                return string.Join(" ", parts);
            }
        }

        public string ToJson()
        {
            var o = new Json.Obj
            {
                { "version", version },
                { "backend", backend },
                { "model", model },
                { "voice", voice },
                { "actorName", actorName },
                { "actorGuid", actorGuid },
                { "lineName", lineName },
                { "lineGuid", lineGuid },
                { "markup", markup },
                { "direction", direction },
                { "createdUtc", createdUtc },
                { "durationSec", Round(durationSec) },
            };
            var list = new List<object>();
            foreach (var c in captions)
                list.Add(new Json.Obj { { "start", Round(c.start) }, { "end", Round(c.end) }, { "text", c.text ?? "" } });
            o.Add("captions", list);
            o.Add("cost", cost?.ToJsonObject());
            return Json.Write(o);
        }

        /// <summary>Reads JSON written by <see cref="ToJson"/>; throws FormatException when it isn't an object.</summary>
        public static WavMetadata FromJson(string json)
        {
            if (!(Json.Parse(json) is Dictionary<string, object> root)) throw new FormatException("Clip metadata isn't a JSON object.");
            var m = new WavMetadata
            {
                version = (int)Num(root, "version", 1),
                backend = Str(root, "backend"),
                model = Str(root, "model"),
                voice = Str(root, "voice"),
                actorName = Str(root, "actorName"),
                actorGuid = Str(root, "actorGuid"),
                lineName = Str(root, "lineName"),
                lineGuid = Str(root, "lineGuid"),
                markup = Str(root, "markup"),
                direction = Str(root, "direction"),
                createdUtc = Str(root, "createdUtc"),
                durationSec = (float)Num(root, "durationSec", 0),
            };
            if (Json.Get(root, "captions") is List<object> captions)
                foreach (var item in captions)
                    if (item is Dictionary<string, object> c)
                        m.captions.Add(new CaptionSegment((float)Num(c, "start", 0), (float)Num(c, "end", 0), Str(c, "text") ?? ""));
            if (Json.Get(root, "cost") is Dictionary<string, object> cost) m.cost = CostRecord.FromJsonObject(cost);
            return m;
        }

        internal static double Round(double v) => Math.Round(v, 3);
        internal static string Str(Dictionary<string, object> o, string key) => o.TryGetValue(key, out var v) ? v as string : null;
        internal static double Num(Dictionary<string, object> o, string key, double fallback) =>
            o.TryGetValue(key, out var v) && v is double d ? d : fallback;
    }

    /// <summary>
    /// What a take cost (or is estimated to cost), with the rates used, so old records stay interpretable when prices change.
    /// </summary>
    public sealed class CostRecord
    {
        public const string Billed = "billed";          // from the service's own usage counts
        public const string Derived = "derived";        // computed from the clip length or the request
        public const string Unknown = "unknown (backfilled)";

        public double usd = -1;                          // −1 = unknown
        public string basis = Unknown;
        public int inputTokens, outputTokens, characters;

        // Rates snapshot
        public double inputUsdPerMillionTokens, outputUsdPerMillionTokens, usdPerMillionCharacters;
        public double outputTokensPerSecond;

        public bool IsKnown => usd >= 0;

        /// <summary>"$0.0011 billed", or "cost unknown".</summary>
        public string Summary => IsKnown ? $"{FormatUsd(usd)} {basis}" : "cost unknown";

        /// <summary>Dollars with two significant digits below $1, so sub-cent amounts show: $0.00022, $0.0012, $0.012, $0.50, $1.23.</summary>
        public static string FormatUsd(double usd)
        {
            if (usd < 0) return "$?";
            if (usd == 0) return "$0";
            var decimals = usd >= 1 ? 2 : Math.Min(8, Math.Max(2, 1 - (int)Math.Floor(Math.Log10(usd))));
            return "$" + usd.ToString("F" + decimals, CultureInfo.InvariantCulture);
        }

        internal Json.Obj ToJsonObject() => new()
        {
            { "usd", usd < 0 ? -1 : Math.Round(usd, 8) },
            { "basis", basis },
            { "inputTokens", inputTokens },
            { "outputTokens", outputTokens },
            { "characters", characters },
            { "inputUsdPerMillionTokens", inputUsdPerMillionTokens },
            { "outputUsdPerMillionTokens", outputUsdPerMillionTokens },
            { "usdPerMillionCharacters", usdPerMillionCharacters },
            { "outputTokensPerSecond", WavMetadata.Round(outputTokensPerSecond) },
        };

        internal static CostRecord FromJsonObject(Dictionary<string, object> o) => new()
        {
            usd = WavMetadata.Num(o, "usd", -1),
            basis = WavMetadata.Str(o, "basis") ?? Unknown,
            inputTokens = (int)WavMetadata.Num(o, "inputTokens", 0),
            outputTokens = (int)WavMetadata.Num(o, "outputTokens", 0),
            characters = (int)WavMetadata.Num(o, "characters", 0),
            inputUsdPerMillionTokens = WavMetadata.Num(o, "inputUsdPerMillionTokens", 0),
            outputUsdPerMillionTokens = WavMetadata.Num(o, "outputUsdPerMillionTokens", 0),
            usdPerMillionCharacters = WavMetadata.Num(o, "usdPerMillionCharacters", 0),
            outputTokensPerSecond = WavMetadata.Num(o, "outputTokensPerSecond", 0),
        };
    }
}
