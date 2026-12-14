using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TextToSpeech.Editor
{
    /// <summary>
    /// Characters sent to each service this calendar month, per machine (UserSettings/, never in a build),
    /// so free-tier allowances are visible on the settings page. Resets when the month changes.
    /// </summary>
    public static class UsageTally
    {
        /// <summary>Free characters per month, or 0 when the service has no character allowance (Gemini is rate-limited instead).</summary>
        public static long FreeAllowance(TtsBackendId id) => id switch
        {
            TtsBackendId.ChirpHD => 1_000_000,
            TtsBackendId.Azure => 500_000,
            _ => 0,
        };

        [Serializable]
        class Data
        {
            public string month;
            public long gemini;
            public long chirp;
            public long azure;
            public List<Calibration> calibration = new();   // kept across months
        }

        /// <summary>Audio seconds and output tokens of every Gemini take with usage counts, per model.</summary>
        [Serializable]
        public class Calibration
        {
            public string model;
            public int takes;
            public double seconds;
            public long outputTokens;
            public double TokensPerSecond => seconds > 0 ? outputTokens / seconds : 0;
        }

        /// <summary>Records a Gemini take's real output tokens against its clip length.</summary>
        public static void AddCalibration(string model, double seconds, int outputTokens)
        {
            if (string.IsNullOrEmpty(model) || seconds <= 0 || outputTokens <= 0) return;
            var d = Load();
            var c = d.calibration.Find(x => x.model == model);
            if (c == null) d.calibration.Add(c = new Calibration { model = model });
            c.takes++;
            c.seconds += seconds;
            c.outputTokens += outputTokens;
            Save(d);
        }

        /// <summary>The measured output tokens per second for a model (total tokens ÷ total seconds), or null before any take.</summary>
        public static Calibration GetCalibration(string model)
        {
            var c = Load().calibration.Find(x => x.model == model);
            return c != null && c.seconds > 0 ? c : null;
        }

        static void Save(Data d)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllText(FilePath, JsonUtility.ToJson(d, true));
        }

        static string s_FilePath = "UserSettings/TextToSpeechUsage.json";
        static Data s_Data;

        /// <summary>Tests point this at Temp/; changing it drops the cached data.</summary>
        internal static string FilePath
        {
            get => s_FilePath;
            set { s_FilePath = value; s_Data = null; }
        }

        static string MonthOf(DateTime time) => time.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

        public static void Add(TtsBackendId id, int characters) => Add(id, characters, DateTime.Now);

        internal static void Add(TtsBackendId id, int characters, DateTime now)
        {
            var d = Load();
            if (d.month != MonthOf(now)) d = s_Data = new Data { month = MonthOf(now), calibration = d.calibration };
            switch (id)
            {
                case TtsBackendId.Gemini: d.gemini += characters; break;
                case TtsBackendId.ChirpHD: d.chirp += characters; break;
                case TtsBackendId.Azure: d.azure += characters; break;
            }
            Save(d);
        }

        public static long Get(TtsBackendId id) => Get(id, DateTime.Now);

        internal static long Get(TtsBackendId id, DateTime now)
        {
            var d = Load();
            if (d.month != MonthOf(now)) return 0;
            return id switch
            {
                TtsBackendId.Gemini => d.gemini,
                TtsBackendId.ChirpHD => d.chirp,
                TtsBackendId.Azure => d.azure,
                _ => 0,
            };
        }

        /// <summary>
        /// The characters a request is billed for: Gemini counts the spoken text; Google Cloud and Azure
        /// count the whole SSML, markup included.
        /// </summary>
        internal static int CountCharacters(TtsBackendId id, TtsRequest request)
        {
            switch (id)
            {
                case TtsBackendId.Gemini:
                    var total = 0;
                    if (Json.Get(Json.Parse(request.Body), "input", 0, "content") is List<object> content)
                        foreach (var item in content)
                            if (Json.Get(item, "text") is string text) total += text.Length;
                    return total;
                case TtsBackendId.ChirpHD:
                    return Json.Get(Json.Parse(request.Body), "input", "ssml") is string ssml ? ssml.Length : 0;
                default:
                    return request.Body?.Length ?? 0;
            }
        }

        static Data Load()
        {
            if (s_Data != null) return s_Data;
            s_Data = new Data();
            if (File.Exists(FilePath))
            {
                try { JsonUtility.FromJsonOverwrite(File.ReadAllText(FilePath), s_Data); }
                catch (Exception e) { Debug.LogWarning($"Text to Speech: could not read {FilePath}: {e.Message}"); }
            }
            s_Data.calibration ??= new List<Calibration>();
            return s_Data;
        }
    }
}
