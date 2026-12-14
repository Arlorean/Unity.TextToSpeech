using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    public sealed class AzureTtsBackend : ITtsBackend
    {
        public TtsBackendId Id => TtsBackendId.Azure;
        public string DisplayName => "Azure AI Speech";
        public TtsFeature Supported => TtsFeature.Pause | TtsFeature.Emphasis | TtsFeature.Prosody | TtsFeature.Style
            | TtsFeature.Phoneme | TtsFeature.Sub | TtsFeature.SayAs | TtsFeature.LineDirection;
        public IMarkupTranslator Translator { get; } = new AzureSsmlTranslator();

        public bool IsConfigured(out string problem)
        {
            problem = string.IsNullOrEmpty(CredentialStore.GetKey(Id))
                ? $"No Azure Speech key set (Project Settings › Text to Speech, or {CredentialStore.EnvironmentVariable(Id)})."
                : null;
            return problem == null;
        }

        public async Task<TtsResult> SendAsync(TtsRequest request, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>
            {
                { "Ocp-Apim-Subscription-Key", CredentialStore.GetKey(Id) },
                { "X-Microsoft-OutputFormat", "riff-24khz-16bit-mono-pcm" },
                { "User-Agent", "Unity.TextToSpeech" },
            };
            var response = await HttpUtil.PostAsync(request, headers, ct);
            if (!response.IsSuccess) throw new TtsException("Azure: " + response.ErrorMessage);
            if (response.Data == null || response.Data.Length == 0) throw new TtsException("Azure: the response contained no audio.");
            var wav = WavUtility.EnsureWav(response.Data, 24000);
            WavUtility.TryGetFormat(wav, out var sampleRate, out _, out _);
            return new TtsResult { Wav = wav, SampleRate = sampleRate, ElapsedMs = response.ElapsedMs };
        }

        public async Task<string> TestConnectionAsync(CancellationToken ct)
        {
            if (!IsConfigured(out var problem)) throw new TtsException(problem);
            var voices = await AzureVoiceCatalog.LoadAsync(ct, forceReload: true);
            return $"Azure key OK ({voices.Count} voices in {TextToSpeechSettings.Instance.azureRegion}).";
        }
    }
}
