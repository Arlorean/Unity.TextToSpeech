using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    public sealed class GeminiTtsBackend : ITtsBackend
    {
        static readonly int[] k_RetryDelaysMs = { 2000, 4000, 8000 };

        public TtsBackendId Id => TtsBackendId.Gemini;
        public string DisplayName => "Gemini Flash TTS";
        public TtsFeature Supported => TtsFeature.Pause | TtsFeature.Emphasis | TtsFeature.Prosody | TtsFeature.Style
            | TtsFeature.VocalSounds | TtsFeature.Sub | TtsFeature.SayAs | TtsFeature.LineDirection;
        public IMarkupTranslator Translator { get; } = new GeminiTranslator();

        public bool IsConfigured(out string problem)
        {
            problem = string.IsNullOrEmpty(CredentialStore.GetKey(Id))
                ? $"No Gemini API key set (Project Settings › Text to Speech, or {CredentialStore.EnvironmentVariable(Id)})."
                : null;
            return problem == null;
        }

        Dictionary<string, string> AuthHeaders => new() { { "x-goog-api-key", CredentialStore.GetKey(Id) } };

        public async Task<TtsResult> SendAsync(TtsRequest request, CancellationToken ct)
        {
            // The free tier is rate-limited: retry 429 with backoff before failing.
            HttpResponse response;
            var attempt = 0;
            while (true)
            {
                response = await HttpUtil.PostAsync(request, AuthHeaders, ct);
                if (response.Status != 429 || attempt >= k_RetryDelaysMs.Length) break;
                await Task.Delay(k_RetryDelaysMs[attempt++], ct);
            }
            if (!response.IsSuccess) throw new TtsException("Gemini: " + response.ErrorMessage);

            var root = Json.Parse(response.Text);
            var audio = FindAudioBase64(root);
            if (audio == null)
            {
                var text = response.Text;
                throw new TtsException("Gemini: the response contained no audio. " + (text.Length > 300 ? text.Substring(0, 300) + "…" : text));
            }
            var wav = WavUtility.EnsureWav(Convert.FromBase64String(audio), 24000);
            WavUtility.TryGetFormat(wav, out var sampleRate, out _, out _);
            var (input, output) = FindUsage(root);
            return new TtsResult { Wav = wav, SampleRate = sampleRate, ElapsedMs = response.ElapsedMs, InputTokens = input, OutputTokens = output };
        }

        /// <summary>
        /// The billed token counts. The interactions API reports usage.total_input_tokens / total_output_tokens
        /// (seen 2026-11-09); generateContent's usageMetadata.promptTokenCount / candidatesTokenCount (either casing)
        /// is accepted too. Nulls when the response has neither.
        /// </summary>
        internal static (int? Input, int? Output) FindUsage(object root)
        {
            static int? Int(object o) => o is double d ? (int)d : null;
            if (Json.Get(root, "usage") is Dictionary<string, object> usage)
                return (Int(Json.Get(usage, "total_input_tokens")), Int(Json.Get(usage, "total_output_tokens")));
            var meta = Json.Get(root, "usageMetadata") ?? Json.Get(root, "usage_metadata");
            if (meta is Dictionary<string, object>)
                return (Int(Json.Get(meta, "promptTokenCount") ?? Json.Get(meta, "prompt_token_count")),
                        Int(Json.Get(meta, "candidatesTokenCount") ?? Json.Get(meta, "candidates_token_count")));
            return (null, null);
        }

        /// <summary>
        /// The audio is the last content item with type "audio" in the model_output step.
        /// Searched recursively so small shape changes in the response don't break it.
        /// </summary>
        internal static string FindAudioBase64(object node)
        {
            string found = null;
            Visit(node);
            return found;

            void Visit(object n)
            {
                switch (n)
                {
                    case Dictionary<string, object> obj:
                        var isAudio = obj.TryGetValue("type", out var t) && t is string ts && ts == "audio"
                            || obj.TryGetValue("mime_type", out var m) && m is string ms && ms.StartsWith("audio/")
                            || obj.TryGetValue("mimeType", out var m2) && m2 is string ms2 && ms2.StartsWith("audio/");
                        if (isAudio && obj.TryGetValue("data", out var d) && d is string data && data.Length > 0) found = data;
                        foreach (var v in obj.Values) Visit(v);
                        break;
                    case List<object> list:
                        foreach (var v in list) Visit(v);
                        break;
                }
            }
        }

        public async Task<string> TestConnectionAsync(CancellationToken ct)
        {
            if (!IsConfigured(out var problem)) throw new TtsException(problem);
            // Fetching a model's metadata is free and validates the key.
            var model = new GeminiVoiceProfile().model;
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}";
            var response = await HttpUtil.SendAsync("GET", url, null, null, AuthHeaders, ct);
            if (!response.IsSuccess) throw new TtsException("Gemini: " + response.ErrorMessage);
            return $"Gemini key OK ({model} available).";
        }
    }
}
