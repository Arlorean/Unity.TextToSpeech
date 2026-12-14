using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TextToSpeech.Editor
{
    [Flags]
    public enum TtsFeature
    {
        Pause = 1, Emphasis = 2, Prosody = 4, Style = 8,
        VocalSounds = 16, Phoneme = 32, Sub = 64, SayAs = 128, LineDirection = 256
    }

    /// <summary>Everything a translator may read.</summary>
    public sealed class TtsLineContext
    {
        public DialogueLine Line;
        public VoiceActor Actor;
        public string Direction;
        public TextToSpeechSettings Settings;

        public static TtsLineContext For(DialogueLine line, TextToSpeechSettings settings) => new()
        {
            Line = line,
            Actor = line.actor,
            Direction = line.direction,
            Settings = settings,
        };

        /// <summary>For synthesis without a DialogueLine (Test voice, smoke test); Line is null.</summary>
        public static TtsLineContext For(VoiceActor actor, string direction, TextToSpeechSettings settings) => new()
        {
            Actor = actor,
            Direction = direction,
            Settings = settings,
        };
    }

    /// <summary>What a translator produces.</summary>
    public sealed class TtsRequest
    {
        public string Url;
        public string ContentType;                // application/json or application/ssml+xml
        public string Body;                       // shown in the inspector's payload preview
        public Dictionary<string, string> Headers = new();  // keys added by the transport
        public string Model, Voice;               // recorded on the take
    }

    public sealed class TtsResult
    {
        public byte[] Wav;                        // always a full RIFF WAV
        public int SampleRate;
        public long ElapsedMs;
        public TtsRequest Request;                // set by TextToSpeechGenerator after sending
        public int? InputTokens, OutputTokens;    // the service's own usage counts, when it reports them (Gemini)
    }

    /// <summary>A service error worth showing to the user as-is.</summary>
    public sealed class TtsException : Exception
    {
        public TtsException(string message) : base(message) { }
    }

    public interface IMarkupTranslator
    {
        TtsRequest Translate(VomlDocument doc, TtsLineContext ctx, List<VomlDiagnostic> diagnostics);
    }

    public interface ITtsBackend
    {
        TtsBackendId Id { get; }
        string DisplayName { get; }
        TtsFeature Supported { get; }
        IMarkupTranslator Translator { get; }
        bool IsConfigured(out string problem);    // e.g. "No Gemini API key set"
        Task<TtsResult> SendAsync(TtsRequest request, CancellationToken ct);
        /// <summary>A free call that checks the key and endpoint; returns a short success message.</summary>
        Task<string> TestConnectionAsync(CancellationToken ct);
    }

    public static class TtsBackendRegistry
    {
        static readonly Dictionary<TtsBackendId, ITtsBackend> s_Backends = new()
        {
            { TtsBackendId.Gemini, new GeminiTtsBackend() },
            { TtsBackendId.ChirpHD, new ChirpTtsBackend() },
            { TtsBackendId.Azure, new AzureTtsBackend() },
        };

        public static ITtsBackend Get(TtsBackendId id) => s_Backends[id];
        public static IEnumerable<ITtsBackend> All => s_Backends.Values;
    }
}
