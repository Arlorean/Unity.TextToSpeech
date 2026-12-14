using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    public sealed class ChirpTtsBackend : ITtsBackend
    {
        public TtsBackendId Id => TtsBackendId.ChirpHD;
        public string DisplayName => "Chirp 3 HD";
        public TtsFeature Supported => TtsFeature.Pause | TtsFeature.Emphasis | TtsFeature.Prosody
            | TtsFeature.Phoneme | TtsFeature.Sub | TtsFeature.SayAs;
        public IMarkupTranslator Translator { get; } = new ChirpSsmlTranslator();

        public bool IsConfigured(out string problem)
        {
            problem = string.IsNullOrEmpty(CredentialStore.GetKey(Id))
                ? $"No Google Cloud TTS API key set (Project Settings › Text to Speech, or {CredentialStore.EnvironmentVariable(Id)})."
                : null;
            return problem == null;
        }

        Dictionary<string, string> AuthHeaders => new() { { "x-goog-api-key", CredentialStore.GetKey(Id) } };

        public async Task<TtsResult> SendAsync(TtsRequest request, CancellationToken ct)
        {
            var response = await HttpUtil.PostAsync(request, AuthHeaders, ct);
            if (!response.IsSuccess) throw new TtsException("Chirp: " + response.ErrorMessage);
            if (Json.Get(Json.Parse(response.Text), "audioContent") is not string audio || audio.Length == 0)
                throw new TtsException("Chirp: the response contained no audioContent.");
            var wav = WavUtility.EnsureWav(Convert.FromBase64String(audio), 24000);
            WavUtility.TryGetFormat(wav, out var sampleRate, out _, out _);
            return new TtsResult { Wav = wav, SampleRate = sampleRate, ElapsedMs = response.ElapsedMs };
        }

        public async Task<string> TestConnectionAsync(CancellationToken ct)
        {
            if (!IsConfigured(out var problem)) throw new TtsException(problem);
            // Listing voices is free and validates the key.
            var response = await HttpUtil.SendAsync("GET", "https://texttospeech.googleapis.com/v1/voices?languageCode=en-GB",
                null, null, AuthHeaders, ct);
            if (!response.IsSuccess) throw new TtsException("Chirp: " + response.ErrorMessage);
            var count = 0;
            if (Json.Get(Json.Parse(response.Text), "voices") is List<object> voices)
                foreach (var v in voices)
                    if (Json.Get(v, "name") is string n && n.Contains("Chirp3-HD")) count++;
            return $"Google Cloud TTS key OK ({count} en-GB Chirp 3 HD voices).";
        }
    }
}
