# Text to Speech for Unity — Design

Nov 2, 2026 · @Adam · updated Dec 14, 2026

This began as the implementation plan for a "Unity Voice-Over Generator". The tool is now **Text to Speech**, published as the UPM package `com.arlorean.text-to-speech` (see [Packaging and distribution](#packaging-and-distribution)). The plan's later sections keep dated notes on what was tested and decided.

## Overview

An editor-only tool where each line of dialogue is a ScriptableObject holding text in one unified markup (VOML). One click translates it for the chosen TTS service, generates a WAV, imports it as an AudioClip and plays it in the editor.

- **Scope:** Unity 6 editor tooling only (developed on 6000.6). Nothing calls a TTS service from a player build, and no API keys ship with the game.
- **Assets:** a `VoiceActor` SO per character, a `DialogueLine` SO per line (referencing its actor), and one `TextToSpeechSettings` SO for the output folder and service settings.
- **Backends (all usable for free at our \~5 minutes of dialogue):**
  - **Gemini 3.8 Flash TTS** (`gemini-3.8-flash-tts`) — the latest Gemini TTS model, and it has a free tier on the Gemini API. This replaces the 3.1 preview we discussed earlier. Best for acted, emotional lines.
  - **Google Cloud Chirp 3 HD** — 1 million characters free per month; natural, predictable, with SSML for pauses, pace and pronunciation.
  - **Azure AI Speech (neural voices)** — 0.5 million characters free per month on the F0 tier, which stops at the limit instead of billing. Fullest SSML support, including speaking styles on some voices.
- **Clips:** every generation is kept under the configured output folder, in a `{model}/{voice}` subfolder, with a Unity-style unique name taken from the start of its markup (`Stay close`, `Stay close (1)`…). Nothing is deleted for now.

## Unified markup (VOML)

VOML is a small XML dialect modelled on SSML, so it reads naturally and maps cleanly to the two SSML services. Each backend's translator converts it, and anything a service can't do is dropped with a visible warning instead of failing silently.

Example of a line as typed into the inspector:

```xml
<style name="whispering urgently">Wait... <pause len="short"/> did you hear that?</style>
<sound name="gasp"/> I told you <emph>never</emph> to come back.
The <phoneme ipa="ˈvæl.ɪ.ɡɑːr">Valigar</phoneme> are <prosody rate="slow">coming</prosody>.
```

Rules:

- The text is wrapped in a hidden `<voml>` root before parsing, so the author never types it.
- `&` and `<` in dialogue must be written `&amp;` and `&lt;`; the parser reports the line and column of any error.
- Unknown tags or attributes are errors, not silently ignored.
- Each `DialogueLine` also has a plain-text **Direction** field ("tired, bitter") for whole-line acting notes.

How each tag maps to each service:

| VOML | Gemini 3.8 Flash TTS | Chirp 3 HD (SSML) | Azure SSML |
| --- | --- | --- | --- |
| `<pause len="short\|medium\|long"/>` or `ms="700"` | `<short pause>` / `<long pause>` (medium → short; 700 ms or more → long) | `<break time="250ms\|500ms\|1000ms"/>` or the given ms | `<break time="…"/>` |
| `<emph level="moderate\|strong">word</emph>` | word in CAPITALS | `<prosody volume="+2dB">` (no `<emphasis>` tag; amount set in settings) | `<emphasis level="…">` |
| `<prosody rate pitch volume>` | turned into style words ("speaking slowly") on the line's style; warns if it covers only part of the line | `<prosody>` | `<prosody>` |
| `<style name degree>` | `speech_metadata.style` | dropped, warning | `<mstts:express-as style styledegree>` (only some voices) |
| `<sound name="sigh\|laugh\|gasp\|cough\|breath…"/>` | `<sigh>`, `<laugh>`, `<gasp>`… | dropped, warning | dropped, warning |
| `<phoneme ipa="…">word</phoneme>` | the word as written, warning | `<phoneme alphabet="ipa" ph="…">` | `<phoneme alphabet="ipa" ph="…">` |
| `<sub alias="…">text</sub>` | alias text | `<sub alias="…">` | `<sub alias="…">` |
| `<say-as as="characters\|cardinal\|date">` | inner text | `<say-as interpret-as="…">` | `<say-as interpret-as="…">` |
| Direction field | `speech_metadata.style` (joined with any whole-line `<style>`) | ignored, warning | `express-as` if it names a style the voice supports, otherwise warning |

Gemini's tag and emphasis conventions come from the [Gemini speech generation guide](https://ai.google.dev/gemini-api/docs/speech-generation). Chirp's supported SSML elements come from the [Chirp 3 HD docs](https://docs.cloud.google.com/text-to-speech/docs/chirp3-hd).

## Architecture and folder layout

The ScriptableObjects live in a runtime assembly so the game can read them; everything that parses, translates, calls services or draws inspectors lives in an editor-only assembly.

```
Packages/com.arlorean.text-to-speech/
  package.json, CHANGELOG.md, LICENSE.md
  Runtime/                      TextToSpeech.Runtime.asmdef  (namespace TextToSpeech)
    VoiceActor.cs, DialogueLine.cs, GeneratedTake.cs, CaptionSegment.cs
    TtsBackendId.cs, VoiceGender.cs
    VoiceProfiles.cs            (GeminiVoiceProfile, ChirpVoiceProfile, AzureVoiceProfile, GeminiVoiceFilter)
  Editor/                       TextToSpeech.Editor.asmdef  (Editor platform only, namespace TextToSpeech.Editor)
    Markup/      VomlParser.cs, VomlNodes.cs, VomlDiagnostic.cs
    Backends/    ITtsBackend.cs (with TtsBackendRegistry), TranslatorUtil.cs
                 Gemini/  GeminiTtsBackend.cs, GeminiTranslator.cs,   GeminiVoiceCatalog.cs
                 Chirp/   ChirpTtsBackend.cs,  ChirpSsmlTranslator.cs, ChirpVoiceCatalog.cs
                 Azure/   AzureTtsBackend.cs,  AzureSsmlTranslator.cs, AzureVoiceCatalog.cs
    Generation/  TextToSpeechGenerator.cs, TextToSpeechMenu.cs, ClipStore.cs, ClipLibrary.cs,
                 WavUtility.cs, WavMetadata.cs, CaptionBuilder.cs, CaptionBackfill.cs,
                 ChangeHash.cs, CostEstimator.cs
    Settings/    TextToSpeechSettings.cs, TextToSpeechSettingsProvider.cs, CredentialStore.cs, UsageTally.cs
    Inspectors/  DialogueLineEditor.cs, VoiceActorEditor.cs, VoicePickerField.cs,
                 ClipMetadataHeader.cs, EditorAudioPreview.cs
    Util/        AssetUtility.cs, HttpUtil.cs, Json.cs, LanguageNames.cs, LanguageOptions.cs
  Tests/Editor/                 TextToSpeech.Tests.asmdef
    VomlParserTests.cs, TranslatorGoldenTests.cs (Golden/*.voml → *.golden), ClipStoreTests.cs,
    ClipLibraryTests.cs, ChangeHashTests.cs, CostEstimatorTests.cs, TakeMetadataTests.cs,
    UsageTallyTests.cs, VoiceCatalogTests.cs, VoicePickerTests.cs, WavMetadataTests.cs
    Data/        recorded service responses used as fixtures
```

One Generate click runs this pipeline:

1. `DialogueLine` gives its markup, direction and actor to `TextToSpeechGenerator`.
2. `VomlParser` turns the markup into a node tree, collecting any errors.
3. The chosen backend's translator turns the tree into that service's request, collecting warnings.
4. The backend sends the HTTPS request and returns WAV bytes.
5. `ClipStore` writes the WAV under a unique name, imports it and returns the `AudioClip`.
6. The line records the new take and its change hash; Play previews it.

## Data model

Each actor keeps a voice profile for every backend, so a whole cast can be switched between services for A/B listening without losing any settings. A line always uses its actor's service (the per-line backend override in the original plan was removed).

```csharp
public enum TtsBackendId { Gemini, ChirpHD, Azure }

[Serializable] public class GeminiVoiceProfile {
    public string model = "gemini-3.8-flash-lite-tts";   // or gemini-3.8-flash-tts
    public string voice = "Kore";                    // voice library id ("kore", "en-us-sami"), matched ignoring case
    [Tooltip("Natural-language … prompt …")]         // sent as speech_metadata.style on every content item
    [TextArea] public string baseStyle;              // e.g. "gravelly, weary veteran"
}
// Picker filters — on the actor, NOT in a profile, so they never change a line's hash.
public enum VoiceGender { Any, Male, Female }       // voices tagged neutral match Male and Female
[Serializable] public class GeminiVoiceFilter {
    public string pitch = "", style = "", useCase = "", accent = "";   // "" = Any
}
[Serializable] public class ChirpVoiceProfile {
    public string languageCode = "en-GB";
    public string voiceName = "en-GB-Chirp3-HD-Charon";
    [Range(0.25f, 2f)] public float speakingRate = 1f;
}
[Serializable] public class AzureVoiceProfile {
    public string languageCode = "en-GB";
    public string voiceName = "en-GB-RyanNeural";
    public string defaultStyle;                      // optional express-as style
    [Range(0.01f, 2f)] public float styleDegree = 1f;
}

[CreateAssetMenu(menuName = "Text to Speech/Voice Actor")]
public class VoiceActor : ScriptableObject {
    public TtsBackendId defaultBackend = TtsBackendId.Gemini;   // with gemini.model, shown as one Model dropdown
    public VoiceGender gender = VoiceGender.Any;     // filters all three voice pickers
    public string language = "en-GB";                // "" = any, "en" = any English, "en-GB" = one variant; all three pickers
    public GeminiVoiceFilter geminiFilter = new();
    public GeminiVoiceProfile gemini = new();
    public ChirpVoiceProfile chirp = new();
    public AzureVoiceProfile azure = new();
    [TextArea] public string sampleMarkup = "This is a test of my voice. How does it sound?";   // Sample player text; not hashed
}

[Serializable] public class CaptionSegment { public float start, end; public string text; }

[Serializable] public class GeneratedTake {
    public AudioClip clip;
    public TtsBackendId backend;
    public string model, voice;      // what actually produced it
    public string changeHash;        // hash of everything that went into the request
    [TextArea] public string markupSnapshot, directionSnapshot;
    public string createdUtc;        // ISO 8601
    public List<CaptionSegment> captions = new();   // also embedded in the WAV
    public double costUsd = -1;      // −1 when unknown
    public string costBasis;         // billed, derived or unknown
    public int inputTokens, outputTokens, billedCharacters;
}

[CreateAssetMenu(menuName = "Text to Speech/Dialogue Line")]
public class DialogueLine : ScriptableObject {
    public VoiceActor actor;
    [TextArea(3, 10)] public string markup;
    [TextArea] public string direction;          // whole-line acting note
    public AudioClip currentClip;                // what the game plays
    public List<GeneratedTake> takes = new();    // every generation, newest last
    public IReadOnlyList<CaptionSegment> CurrentCaptions { get; }   // captions of currentClip's take
    public CaptionSegment CaptionAt(float time);                    // null between captions
    public TtsBackendId ResolvedBackend => actor != null ? actor.defaultBackend : TtsBackendId.Gemini;
}
```

`TextToSpeechSettings` is one editor asset found by `AssetDatabase.FindAssets("t:TextToSpeechSettings")`, created on first use at `Assets/Settings/TextToSpeechSettings.asset`:

| Field | Default | Notes |
| --- | --- | --- |
| `outputDirectory` | `Assets/Audio/TextToSpeech/Generated` | Must be under `Assets/` so clips import as AudioClips |
| `geminiEndpoint` | `https://generativelanguage.googleapis.com/v1beta/interactions` |  |
| `chirpEndpoint` | `https://texttospeech.googleapis.com/v1/text:synthesize` |  |
| `azureRegion` | `uksouth` | Builds `https://{region}.tts.speech.microsoft.com/cognitiveservices/v1` |
| `chirpEmphasisVolume` | `+2dB` | Stand-in for `<emph>`, which Chirp lacks |
| `geminiVoicesEndpoint`, `chirpVoicesEndpoint` | the services' voice-list URLs | Fill the voice pickers |
| `azureEmphasisAsProsody` | off | Use the Chirp-style `<prosody volume>` for `<emph>` on Azure |
| `pauseShortMs` / `pauseMediumMs` / `pauseLongMs` | 250 / 500 / 1000 | Used by the SSML backends |
| Prices and pricing notes | see Cost | Used by `CostEstimator`, snapshotted on every take |
| Import settings | Decompress on load, mono, PCM | Applied to every new clip |

API keys are deliberately not in this asset, because it's committed to version control (see Credentials).

## Core interfaces

The parser produces one backend-neutral tree; each backend pairs a translator (pure, no network, easy to test) with a transport (the HTTP call). Adding a fourth service later means one new folder and one registry entry.

**Markup tree.** Plain sealed classes rather than C# records, which need an extra compiler shim in Unity.

```csharp
public abstract class VomlNode { }
public abstract class VomlContainer : VomlNode { public List<VomlNode> Children = new(); }
public sealed class VomlText    : VomlNode { public string Text; }
public sealed class VomlPause   : VomlNode { public PauseLength Length; public int? Ms; }
public sealed class VomlSound   : VomlNode { public string Name; }
public sealed class VomlEmph    : VomlContainer { public EmphLevel Level; }
public sealed class VomlProsody : VomlContainer { public string Rate, Pitch, Volume; }
public sealed class VomlStyle   : VomlContainer { public string Name; public float Degree = 1f; }
public sealed class VomlPhoneme : VomlNode { public string Ipa, Text; }
public sealed class VomlSub     : VomlNode { public string Alias, Text; }
public sealed class VomlSayAs   : VomlNode { public string As, Text; }
public sealed class VomlDocument : VomlContainer { }

public enum DiagnosticLevel { Info, Warning, Error }
public readonly struct VomlDiagnostic {
    public readonly DiagnosticLevel Level; public readonly string Message;
    public readonly int Line, Column;   // 0 when not tied to a position
}

public static class VomlParser {
    // Wraps markup in <voml>…</voml>, reads it with System.Xml.XmlReader
    // (DtdProcessing.Prohibit), validates tag and attribute names.
    public static VomlDocument Parse(string markup, List<VomlDiagnostic> diagnostics);
}
```

**Backends.**

```csharp
[Flags] public enum TtsFeature {
    Pause = 1, Emphasis = 2, Prosody = 4, Style = 8,
    VocalSounds = 16, Phoneme = 32, Sub = 64, SayAs = 128, LineDirection = 256
}

public sealed class TtsLineContext {          // everything a translator may read
    public DialogueLine Line;
    public VoiceActor Actor;
    public string Direction;
    public TextToSpeechSettings Settings;
}

public sealed class TtsRequest {              // what a translator produces
    public string Url;
    public string ContentType;                // application/json or application/ssml+xml
    public string Body;                       // shown in the inspector's payload preview
    public Dictionary<string, string> Headers = new();  // keys added by the transport
    public string Model, Voice;               // recorded on the take
}

public sealed class TtsResult {
    public byte[] Wav;                        // always a full RIFF WAV
    public int SampleRate;
    public long ElapsedMs;
}

public interface IMarkupTranslator {
    TtsRequest Translate(VomlDocument doc, TtsLineContext ctx, List<VomlDiagnostic> diagnostics);
}

public interface ITtsBackend {
    TtsBackendId Id { get; }
    string DisplayName { get; }
    TtsFeature Supported { get; }
    IMarkupTranslator Translator { get; }
    bool IsConfigured(out string problem);    // e.g. "No Gemini API key set"
    Task<TtsResult> SendAsync(TtsRequest request, CancellationToken ct);
}

public static class TtsBackendRegistry {
    public static ITtsBackend Get(TtsBackendId id);   // Gemini, ChirpHD, Azure
}
```

**Orchestration.**

```csharp
public static class TextToSpeechGenerator {
    // Parse → translate → send → store → record take. Throws nothing to the UI;
    // returns diagnostics plus the new take (null on failure).
    public static Task<GenerationOutcome> GenerateAsync(DialogueLine line, CancellationToken ct);
    public static string ComputeChangeHash(DialogueLine line);   // SHA-256 of markup, direction,
                                                                 // backend, model, voice, profile JSON
    public static TtsRequest PreviewRequest(DialogueLine line, List<VomlDiagnostic> diagnostics);
}
```

Networking uses `UnityWebRequest` awaited directly (`await request.SendWebRequest()`), which Unity 6 supports through `Awaitable`, with a `Progress` bar entry and a Cancel button while a request runs.

## Backend: Gemini 3.8 Flash TTS

Use `gemini-3.8-flash-tts` through the Gemini API's Interactions endpoint with an AI Studio API key; it's free on the free tier, and `gemini-3.8-flash-lite-tts` is a one-field switch. On the paid tier it's $9 per million audio tokens until 31 December 2026 and $18 after, at 25 tokens per second of audio ([pricing](https://ai.google.dev/gemini-api/docs/pricing)).

**Request** (`POST https://generativelanguage.googleapis.com/v1beta/interactions`, header `x-goog-api-key`):

```json
{
  "model": "gemini-3.8-flash-tts",
  "input": [{
    "type": "user_input",
    "content": [{
      "type": "text",
      "text": "Wait... <short pause> did you hear that? <gasp> I told you NEVER to come back.",
      "annotations": [{ "type": "speech_metadata", "style": "gravelly, weary veteran; whispering urgently" }]
    }]
  }],
  "response_format": { "type": "audio" },
  "generation_config": { "speech_config": [ { "voice": "Kore" } ] }
}
```

**Response:** a non-streamed request returns a complete WAV (24 kHz, mono, 16-bit) with its header, so the bytes are written straight to disk. The base64 audio is the last item with `type == "audio"` in `steps[].content[]` of the step whose `type == "model_output"`.

**Translator rules (`GeminiTranslator`):**

- The `text` field is read out verbatim, so it carries only spoken words, inline `<…>` vocal tags and pause tags. Acting notes go in `speech_metadata.style`.
- `style` = actor `baseStyle` + line Direction + any `<style>` that wraps the whole line, joined with "; ". Keep it short: Google warns that long style blocks cause the voice to drift.
- `<emph>` → the words in capitals. `<pause>` → `<short pause>` or `<long pause>`. `<sound name="x"/>` → `<x>`, checked against Google's list of recommended vocal tags (warning for others).
- `<prosody>` over the whole line → style words ("speaking slowly", "higher pitch"). Over part of a line → merged into the line style with a warning suggesting a separate line.
- `<phoneme>` → its word, with a warning (Gemini has no phonetic input). `<sub>` → the alias. `<say-as>` → its text.
- Any literal `<` or `>` left in dialogue is removed so it can't be read as a tag.

**Voices:** the actor's `voice` is an id from Gemini's **Extended Voice Library** (`GET /v1beta/voices`, 2,114 voices in 39 languages as of Nov 2026, all `prebuilt`): the 30 classics are lower-case names (`kore`, `charon`), the rest look like `en-us-sami` or `en-gb-advisor-1`. The service matches ids ignoring case, so older assets holding `"Kore"` keep working. Display names repeat across languages (132 duplicates), so they are never used as keys. A `voice_…` ID made with Gemini's Voice design tool also works (kept for one year after last use). An unknown id fails with HTTP 400 "No matching speaker voice found for name: X and language: ".

**Watch for:** free-tier prompts and outputs are used by Google to improve its products, and the free tier is rate-limited, so the transport retries HTTP 429 with backoff (2 s, 4 s, 8 s) before failing.

## Backend: Google Cloud Chirp 3 HD

Send SSML to Cloud Text-to-Speech's `text:synthesize` with a Chirp 3 HD voice name. The first 1 million characters each month are free, then $30 per million ([pricing](https://cloud.google.com/text-to-speech/pricing)); billing must be enabled on the project.

**Request** (`POST https://texttospeech.googleapis.com/v1/text:synthesize`, API key in the `x-goog-api-key` header):

```json
{
  "input": { "ssml": "<speak>Wait... <break time=\"250ms\"/> did you hear that? I told you <prosody volume=\"+2dB\">never</prosody> to come back.</speak>" },
  "voice": { "languageCode": "en-GB", "name": "en-GB-Chirp3-HD-Charon" },
  "audioConfig": { "audioEncoding": "LINEAR16", "sampleRateHertz": 24000, "speakingRate": 1.0 }
}
```

**Response:** `{ "audioContent": "<base64>" }`. Decode it and pass it through `WavUtility.EnsureWav`, which checks for the `RIFF` header and adds one if the bytes are raw PCM.

**Translator rules (`ChirpSsmlTranslator`):**

- Output only the SSML elements Chirp 3 HD supports: `speak`, `say-as`, `p`, `s`, `phoneme`, `sub`, `break`, `audio`, `prosody`, `voice`. Anything else would be silently ignored by the service, so it's handled here instead.
- `<emph>` → `<prosody volume="…">` using the settings value, since there is no `<emphasis>`.
- `<pause len>` → `<break time>` from the settings' millisecond values.
- `<style>`, `<sound>` and the Direction field have no equivalent, so they are dropped with one warning each. Their inner text is kept.
- All text is XML-escaped. The actor's `speakingRate` goes in `audioConfig`, not SSML.

**Watch for:** Chirp's SSML and voice controls are still in Preview, so behaviour may change. The voice name format is `<locale>-Chirp3-HD-<Voice>`, and it uses the same 30 voice names as Gemini, making it easy to compare the two engines on the same voice.

## Backend: Azure AI Speech

Send full SSML to the regional REST endpoint with a Speech resource key on the free F0 tier: 0.5 million neural characters a month, after which requests stop rather than billing ([pricing](https://azure.microsoft.com/pricing/details/cognitive-services/speech-services)).

**Request** (`POST https://{region}.tts.speech.microsoft.com/cognitiveservices/v1`):

| Header | Value |
| --- | --- |
| `Ocp-Apim-Subscription-Key` | the resource key |
| `Content-Type` | `application/ssml+xml` |
| `X-Microsoft-OutputFormat` | `riff-24khz-16bit-mono-pcm` |
| `User-Agent` | `Unity.TextToSpeech` |

```xml
<speak version="1.0" xmlns="http://www.w3.org/2001/10/synthesis"
       xmlns:mstts="http://www.w3.org/2001/mstts" xml:lang="en-GB">
  <voice name="en-GB-RyanNeural">
    <mstts:express-as style="whispering" styledegree="1.5">
      Wait... <break time="250ms"/> did you hear that?
    </mstts:express-as>
    I told you <emphasis level="strong">never</emphasis> to come back.
  </voice>
</speak>
```

**Response:** the body is the WAV file itself (RIFF header included), so it's saved as-is.

**Translator rules (`AzureSsmlTranslator`):**

- Every VOML tag maps one-to-one (see the mapping table), except `<sound>`, which is dropped with a warning.
- `<style>` and the Direction field become `<mstts:express-as>`, but only when the name is a style that voice supports. Speaking styles exist only on some neural voices, so the translator checks the name against a cached style list for the voice and warns otherwise.
- That style list comes from the endpoint's `voices/list` call (`GET https://{region}.tts.speech.microsoft.com/cognitiveservices/voices/list`), cached once per editor session. The actor inspector also uses it to fill a voice dropdown.
- All text is XML-escaped. `<emphasis>` isn't honoured by every voice; if a test shows no effect, switch the setting to the same `<prosody>` fallback Chirp uses.

**Watch for:** the free F0 tier allows up to 3,000 characters of plain text per SSML request ([limits](https://learn.microsoft.com/azure/ai-services/speech-service/speech-services-quotas-and-limits)), which is far more than one line needs.

## Editor tooling

`DialogueLineEditor` is a UI Toolkit custom inspector that adds Generate and Play buttons, a status badge, translation warnings and a list of past takes beneath the normal fields.

**Inspector layout, top to bottom:**

1. Actor, Markup (VOML; multi-line, monospace), Direction, Current Clip. The service is always the actor's.
2. Status badge: *Never generated*, *Up to date* or *Changed since last take* — comparing `ComputeChangeHash` with the current take's hash, refreshed on every edit.
3. Diagnostics box: parser errors (red) and translator warnings for the selected backend (yellow), e.g. "Chirp: `<sound name=\"gasp\">` dropped". Built by calling `PreviewRequest`, so no network is needed.
4. Buttons:
   - **Generate** — labelled with the service and the cost estimate ("Generate (Gemini) · ≈ $…"); disabled while parse errors exist, a request is running, or the backend isn't configured (tooltip says why).
   - **Generate & Play** — the iteration shortcut.
   - **Play** — plays `currentClip`; becomes **Stop** while playing.
   - **Cancel** — stops a running request.
5. **Takes (N)**: each take's name, backend, voice, time, a ▶ button, **Use this take** (sets `currentClip`) and ✕ (remove the take; a dialog offers to keep the clip or move it to the trash, unless another take shares it). A ⚠ marks takes made from different markup than the current text.
6. **Other clips of this markup**: clips already saved for the same markup, model and voice (other lines' takes, Voice Actor samples), found through the markup embedded in each clip (`ClipLibrary`). **Use this take** adds one to the line at no cost; nothing is sent.
7. Foldout **Request preview**: the exact JSON or SSML that would be sent, with a Copy button, for debugging.

`VoiceActorEditor` is **catalogue-driven and dropdown-only**: every voice, language, model and style is picked from a fixed list fetched from the services. There is no free-text option field; a stored value missing from the current list shows as "{value} (not in list)" and is never rewritten. Layout: **Model** (Gemini Flash-Lite TTS — the default — Gemini Flash TTS, Chirp 3 HD, Azure AI Speech; it sets `defaultBackend` and, for Gemini, `gemini.model`), **Gender** (Any / Male / Female), **Language**, **Accent** (Gemini models only), **Voice**, a collapsed **Advanced** foldout with the model's own settings (Gemini: Base Style; Chirp: Speaking Rate; Azure: Default Style, Style Degree), and a **Sample** section: editable sample markup (`sampleMarkup`) and **▶ Play sample**. The sample is generated once with the selected model and voice, saved like a take, and replayed from disk afterwards (nothing sent, $0) until the voice or markup changes. Only the selected model's fields are shown.

- **Language (shared):** a two-level menu over the union of the three services' variants (about 170): "Any", then one submenu per language, e.g. **English (en)** › "Any English", "Australia (AU)" … "United Kingdom (GB)". The field shows "English › United Kingdom (GB)". `LanguageOptions` maps Google's codes to the shared ones (`cmn-CN` → `zh-CN`, `yue-HK` → `zh-HK`, `ar-XA` → `ar-001`). Picking a language moves the Chirp and Azure voices into it if they aren't already (a language picks its main variant: en → en-US, fr → fr-FR); a service without that language keeps its voice and shows "No … voices for xx-YY". Gemini voices aren't moved: they speak any language, and the tag only filters.
- **Accent (shared row, Gemini only):** the Gemini accents in the selected language, nested by variant when the language is broad. Chirp and Azure voices take their accent from the language.
- **Voice lists** are searchable `AdvancedDropdown`s (`VoicePickerField`) with no gender submenus or suffixes. Gender Male or Female lists that gender plus the voices the service tags neutral (Gemini has 57 of them, 1 in en-GB); Any lists every voice once. With a broad language they're nested by variant (English › United States (US) › Kore) and labels gain ` · {language}`.
- **Gemini:** the AI Studio picker's Pitch, Style and Use case filters exist (`geminiFilter`) but are hidden and treated as Any for now (`s_ShowGeminiFacets`). Voice is labelled `{name} · {role or persona group}`. The 30 classic voices are tagged en-US, so they appear under English › United States or Any English. Under it: "{n} voices match" and the selected voice's description. Base Style (under Advanced) is free text by design: a natural-language prompt for Gemini's model, explained in its tooltip. The stored voice stays listed even when the filters exclude it. Without a Gemini key the picker offers the 30 classics.
- **Chirp 3 HD:** Voice (`{name} · {descriptor}`; 53 languages from `texttospeech…/v1/voices`, Chirp3-HD only). Picking a voice sets the profile's `languageCode` from it. Changing the shared language keeps the same voice name if it exists there (e.g. `en-GB-…-Charon` → `en-AU-…-Charon`), else takes the first voice of the actor's gender. A service with no voices for the filters shows a disabled "No … voices for xx-YY" row.
- **Azure:** Voice (`{DisplayName} · N styles`; 153 locales), Default Style (the voice's own styles). Picking a voice sets the profile's `languageCode` from it. Changing the shared language picks the first voice of the actor's gender and clears a style the new voice lacks.
- **Catalogues:** `GeminiVoiceCatalog` (paged at `page_size=1000`, 3 requests, about 1 MB) is cached in `Library/TextToSpeech/GeminiVoices.json` for 7 days; Chirp and Azure lists are fetched once per editor session. All three load in the background when an actor inspector opens; Project Settings › Text to Speech › **Refresh voice lists** refetches them and shows the counts. Language labels come from `LanguageNames` (Azure `LocaleName`, else .NET `CultureInfo`, else a small map for `yue-HK`, `cmn-CN`, `ar-XA`).
- **Hash-neutral filters:** `gender`, `language` and `geminiFilter` live on `VoiceActor`, outside the voice profiles, because `ChangeHash` hashes the resolved profile's JSON. Changing a filter never marks a line "Changed"; picking a different voice does.

**Unique clip names (`ClipStore`):**

- Folder = `{outputDirectory}/{model}/{voice}`: the Gemini model id (`gemini-3.8-flash-lite-tts`), `chirp3-hd` or `azure-neural`, then the voice's unique name in that model (`kore`, `en-gb-storyteller-2`, `en-GB-Chirp3-HD-Charon`, `en-GB-RyanNeural`).
- Base name = the line's markup, tags included, so a clip can be identified without playing it. Whitespace collapses to single spaces, the characters Windows forbids become look-alikes (`<pause len="short"/>` → `‹pause len='short'∕›`, `?` → `？`, `:` → `꞉`, `*` → `∗`, `|` → `ǀ`, `\` → `⧵`), trailing dots go, and anything past 48 characters (`TakeFileNameLength`) is cut at a word with "…". Deep output folders shorten it further to stay under Windows' 260-character path limit, but never below 32. The whole markup is embedded in the WAV, so `ClipLibrary` finds clips by what they say, not by file name.
- Existing names = the file names (without extension) of every `.wav` in that folder.
- `UnityEditor.ObjectNames.GetUniqueName(existingNames, baseName)` gives the next free name exactly the way Unity names duplicated GameObjects: `Stay close`, then `Stay close (1)`, `Stay close (2)`…
- Write `{folder}/{uniqueName}.wav`, call `AssetDatabase.ImportAsset`, apply the import settings through `AudioImporter`, then load the `AudioClip`.
- Never overwrite, and never delete on its own: every take stays on disk and in the line's `takes` list until the user removes it with ✕. Clips made before this layout stay where they are.
- After a successful take: append it to `takes`, set `currentClip`, `EditorUtility.SetDirty(line)`, `AssetDatabase.SaveAssetIfDirty(line)`, and record an Undo step.

**Playing clips in edit mode (`EditorAudioPreview`):** Unity has no public API to preview audio outside Play Mode. The usual route is reflection on the internal `UnityEditor.AudioUtil.PlayPreviewClip` / `StopAllPreviewClips` methods, whose signatures have changed between versions. Wrap that in one class, resolve the methods once, and fall back to a hidden `AudioSource` on a `HideFlags.HideAndDontSave` GameObject if reflection fails.

**Batch tools** (menu *Tools › Text to Speech*): *Generate stale lines in selection* and *Generate all stale lines in project*, run one at a time with a progress bar, skipping lines whose hash is unchanged.

## Embedded captions, metadata and cost

Every generated WAV (takes and samples, through `ClipStore.SaveTake`) carries its own record. The audio is untouched. Players and Unity's importer skip chunks after `data`, so the import test checks that `AudioClip.samples` is unchanged.

**Chunk layout** (`WavUtility.WithMetadata`, idempotent; it drops any earlier LIST/INFO, LIST/adtl, `cue ` and `vomd` first):

| Chunk | Contents | For |
| --- | --- | --- |
| `fmt `, `data`, (`C2PA`) | as the service returned them, in their original order | playback |
| `LIST`/`INFO` | `INAM` caption, `IART` actor, `ICMT` "model · voice", `ISFT` "Unity Text to Speech", `ICRD` date (UTF-8 zstrs) | Explorer, DAWs |
| `cue ` + `LIST`/`adtl` | one cue per caption segment; `labl` text, `ltxt` region length (purpose `rgn `, code page 65001) | DAW markers |
| `vomd` | UTF-8 JSON of `WavMetadata` — the authoritative record | the Inspector header, tools |

**`vomd` schema (version 1):** `version, backend, model, voice, actorName, actorGuid, lineName, lineGuid, markup, direction, createdUtc, durationSec, captions[{start, end, text}], cost{usd, basis, inputTokens, outputTokens, characters, inputUsdPerMillionTokens, outputUsdPerMillionTokens, usdPerMillionCharacters, outputTokensPerSecond, pricingNote}`. `usd` is −1 when unknown. `basis` is `billed` (the service's own counts, or characters counted by its documented rule), `derived` (from the clip length or a rebuilt request, as in the backfill) or `unknown (backfilled)`.

**Captions:** `CaptionBuilder.PlainText` gives the displayed words: sub/say-as/phoneme show their written text, never the alias or IPA, and `<sound>` becomes `[name]`. The text is split at sentence ends, and any piece over 84 characters is split again at a clause or a space. None of the services gives word timings through our REST calls, so `CaptionTimer` aligns each boundary to the nearest silent gap: 10 ms RMS windows; silence below max(−40 dBFS, 10% of the median); gaps of at least 120 ms; the gap must lie within ±35% of the segment length of the character-proportional position, else the proportional position is kept. The take stores the captions as `GeneratedTake.captions`; at runtime, use `DialogueLine.CurrentCaptions` / `CaptionAt(time)`.

**C2PA trade-off:** every Gemini WAV carries a Google-signed content credential whose `c2pa.hash.data` covers the whole file except the C2PA chunk. Appending chunks (and rewriting the RIFF size) means it no longer verifies. The user chose to embed in all clips anyway. It doesn't matter to a game, so the Inspector doesn't mention it.

**Inspector:** `ClipMetadataHeader` hooks `Editor.finishedDefaultHeaderGUI`. It is confirmed to fire for `AudioImporterInspector`. It draws the caption in bold and a "Captions (N)" foldout of timed lines (both selectable, so Ctrl+C copies them), then model · voice, Actor/Line ping buttons, and the cost as "$0.00066 billed (recorded date) · 108 audio tokens". Pricing notes aren't stored in clip records; they only appear in the pre-generation estimate tooltip. Reads are cached by path and write time.

**Cost:** `CostEstimator.Estimate` runs locally on every inspector refresh (never `countTokens`): seconds = words ÷ wpm × 60 + pauses (wpm is the Azure voice's own rate, else 150). Gemini: input ≈ characters ÷ 4, output = seconds × tokens/s. Chirp and Azure: billed characters × rate, plus the free characters left this month. The DialogueLine Generate button and the Sample button show "≈ $…" with a breakdown tooltip, and the batch menu logs an estimated total before and the actual total after. Rates live in `TextToSpeechSettings` (editable), and each record snapshots the rates it used.

| Rate | Default | Source (checked 2026-11-09) |
| --- | --- | --- |
| Gemini Flash (`gemini-3.8-flash-tts`) | $0.50 in / $9.00 out per 1M tokens | AI Studio pricing, Standard tier, to 31 Dec 2026 ($1 / $18 from 1 Jan 2027) |
| Gemini Flash-Lite (`gemini-3.8-flash-lite-tts`) | $0.50 in / $6.00 out per 1M tokens | as above ($1 / $12 from 1 Jan 2027) |
| Gemini audio tokens per second | 25 | measured (see Risks); calibrated per model in `UserSettings/TextToSpeechUsage.json` |
| Chirp 3 HD | $30 per 1M characters | Google Cloud TTS pricing |
| Azure neural | $15 per 1M characters | **unverified**: Microsoft's page hides the figure; third parties say $15–16 |

**Backfill:** *Tools › Text to Speech › Embed Captions in Existing Clips* writes the record into every take-referenced clip, from what the take records; nothing is sent. A clip shared by several lines' takes is written once, for the line whose current clip it is. Clips whose `vomd` already matches the owner take are skipped, so a second run writes nothing. Before writing, the files about to change (and their `.meta`) are copied to `TextToSpeechBackups/{timestamp}/` at the project root (git-ignored); not `Temp/`, which Unity deletes on exit. To restore, copy that folder's `Assets/` back. Clips no take references (test files, samples) are left alone and listed.

## Credentials, cost safety and privacy

Keys live per machine, outside `Assets/`, and never enter version control or a build.

- **Storage (`CredentialStore`):** `UserSettings/TextToSpeechCredentials.json` in the project folder (Unity's per-user folder, git-ignored; this repo's `.gitignore` also names the file explicitly). Environment variables `GEMINI_API_KEY`, `GOOGLE_TTS_API_KEY` and `AZURE_SPEECH_KEY` override the file, which suits CI or a shared machine.
- **Entry:** a *Project Settings › Text to Speech* page (`SettingsProvider`) with masked key fields, the Azure region, and a **Test** button per backend.
- **Restrict the Google keys:** in Google Cloud / AI Studio, limit each key to the one API it calls (Generative Language API, or Cloud Text-to-Speech API).

Cost guards per service:

| Service | Free allowance | What happens past it | Guard to set up |
| --- | --- | --- | --- |
| Gemini 3.8 Flash TTS | Free tier, rate-limited | HTTP 429 until limits reset; billing only if you upgrade the key's project to paid | Keep the AI Studio project on the free tier |
| Chirp 3 HD | 1 million characters / month | Billed automatically at $30 per million | Budget alert plus a daily request quota in Cloud console |
| Azure F0 | 0.5 million neural characters / month | Requests stop until next month | None needed |

The tool also keeps a local tally of characters sent per backend per month, and Gemini's measured tokens per second, in `UserSettings/TextToSpeechUsage.json`, and shows them on the settings page.

**Privacy:** the Gemini free tier lets Google use prompts and outputs to improve its products. If the script is confidential, use Chirp or Azure, or a paid Gemini project.

## Build order and tests

Build Gemini end to end first, since it needs no billing setup, then add the other two behind the same interfaces. Each step ends with something you can try.

1. **Data and settings** — `VoiceActor`, `DialogueLine`, `GeneratedTake`, `TextToSpeechSettings`, `CredentialStore` and the Project Settings page. *Check:* create assets from the Create menu; keys survive an editor restart and don't appear in `git status`.
2. **VOML parser** — node classes, `VomlParser`, diagnostics with line and column. *Check:* EditMode tests for every tag, nesting, bad XML, unknown tags and unescaped `&`.
3. **Translators** — Gemini, Chirp and Azure, each pure C#. *Check:* golden-file tests: `Tests/Editor/Golden/*.voml` in, the expected JSON or SSML per backend out, plus the expected warnings.
4. **Clip store and WAV utility** — unique naming, `EnsureWav`, import settings. *Check:* tests that three saves of `Intro_01` produce `Intro_01`, `Intro_01 (1)`, `Intro_01 (2)`, and that raw PCM gets a valid header.
5. **Gemini transport and Generate button** — HTTP, 429 retry, response parsing, takes list, status badge. *Check:* generate one line, hear it with Play, edit the text and see *Changed since last take*.
6. **Edit-mode audio preview** — reflection wrapper and fallback. *Check:* Play and Stop work outside Play Mode in Unity 6.6.
7. **Chirp 3 HD and Azure transports** — plus the Azure voice and style list. *Check:* the same line on all three backends; compare the takes.
8. **Polish** — request preview foldout, batch generation of stale lines, character tally, the Sample player on actors.

Network calls are tested by hand rather than in the automated suite, so tests run offline and cost nothing. A small *Tools › Text to Speech › Smoke Test* menu item sends one short line to each configured backend for a quick check after Unity or API updates.

## Risks and open questions

- **Mid-line style changes on Gemini.** Gemini applies style per turn. Can one single-speaker request carry several text items with different styles? If yes, the translator can split a line at each partial `<style>`/`<prosody>`; if not, it keeps the current warning. Test this in step 5. *Nov 3, 2026:* a request with two `content` items ("whispering very quietly", then "shouting at the top of your lungs") is accepted (HTTP 200, one 6.3 s clip, `StyleSplitTest.wav`). The style does change audibly mid-clip (confirmed by ear), so the Gemini translator now starts a new content item at each partial `<style>`/`<prosody>` (style = base + direction + whole-line styles + that segment's styles; nested ones stack). Wordless runs such as a trailing "." join their neighbour. The "applies to the whole line" warning is gone.
- **Preview APIs.** Chirp's SSML and voice controls are Preview, so the golden tests act as an early warning when output changes after a service update.
- **Edit-mode playback** relies on an internal Unity class; confirm it on Unity 6.6 in step 6, and keep the `AudioSource` fallback. *Confirmed on 6000.6.0f1 for imported clips. In-memory `AudioClip.Create` clips report "playing" but are silent, so the actor's Sample player saves its clip through `ClipStore` like any take (and replays the saved clip next time, found by `ClipLibrary`) instead of playing it from memory.*
- **Chirp `<prosody rate>`** is honoured (whole sentence: plain 3.84 s, slow 5.47 s, x-slow 7.55 s, 50% 8.20 s), but on a single word the change is hard to hear.
- **Chirp's LINEAR16 header.** `EnsureWav` covers both cases, so whether Chirp's response already includes a WAV header doesn't block anything. *Answered: Chirp's LINEAR16 `audioContent` is a full RIFF WAV. Gemini also returns a full RIFF WAV (`audio/wav`), with an extra `C2PA` provenance chunk after `data`.*
- **Azure `<emphasis>`** may not be honoured by every voice; the settings switch to a `<prosody>` fallback if it isn't. *Both forms are accepted for en-GB-RyanNeural and sound the same by ear, so `<emphasis>` stays the default. Azure rejects dB volumes with HTTP 400, so the Azure translator converts `±NdB` to the equivalent signed percentage (+2dB → +26%) for both the fallback and `<prosody volume>`.*
- **Disk growth.** Takes are never deleted. At 24 kHz 16-bit mono that's about 2.9 MB per minute, so 5 minutes of dialogue regenerated 20 times is roughly 290 MB. Add a "delete unused takes" tool later.
- **Gemini voice language.** The voice library is tagged by language, but nothing tells the service which language to speak in. *Nov 9, 2026:* `speech_config: [{ "voice": "kore", "language": "en-GB" }]` is accepted (HTTP 200, 7.8 s against 7.16 s without it), while `"language_code"` is rejected ("Unknown parameter 'language_code' at 'generation_config.speech_config.speakers[0]'"), so `language` appears to be a real, validated field. Whether it changes the accent hasn't been confirmed by ear yet (`_VoiceTests/LangTest_none.wav` vs `LangTest_language.wav`). Until then the language is a picker filter only and isn't sent. If it does change the accent, a `languageCode` belongs in `GeminiVoiceProfile` (a one-off "Changed" flip for Gemini lines). Extended ids also work on `gemini-3.8-flash-lite-tts` (`en-us-sami` OK).
- **Gemini usage fields and tokens per second.** *Nov 9, 2026:* the `/v1beta/interactions` response carries `usage { total_input_tokens, total_output_tokens, input_tokens_by_modality, output_tokens_by_modality, total_tokens, … }` beside `steps` (fixture: `Tests/Editor/Data/gemini-interactions-response.json`). "Testing." on Flash-Lite gave 3 input and 36 audio output tokens for 1.44 s; a 4.32 s line gave 108. Both are exactly **25 audio tokens per second**, matching AI Studio's "25 tokens per second of audio", not the 32 tokens/s some notes quote (that figure is for audio *input*). The style annotation doesn't appear to count as input. `GeminiTtsBackend.FindUsage` also accepts generateContent's `usageMetadata` names.
- **Live check, Nov 9, 2026** ("Hold position. ‹short pause› We move on my signal.", a scratch folder, since deleted): Gemini Flash-Lite estimate ≈ $0.00047, actual $0.00066 billed (the clip ran 4.32 s against 3.05 s estimated; Gemini adds lead-in and trailing silence); Chirp ≈ $0.0022, actual $0.0022 (73 characters); Azure ≈ $0.0036, actual $0.0036 (241 characters). All three clips imported with the metadata chunks and unchanged lengths.
- **Content filters.** Gemini can refuse lines it classes as harmful; the transport should show the service's error message in the diagnostics box rather than a generic failure.

## Packaging and distribution

*Dec 14, 2026.* The tool moved from `Assets/TextToSpeech/` to an embedded UPM package so other projects can install it from the Package Manager with **Install package from git URL...**:

```
https://github.com/Arlorean/Unity.TextToSpeech.git?path=Packages/com.arlorean.text-to-speech
```

- **Naming:** `com.arlorean.text-to-speech`, lower-case with hyphens like the sibling packages `com.arlorean.unity-agent` and `com.arlorean.anny`. Display name "Text to Speech". The assemblies keep their names (`TextToSpeech.Runtime`, `TextToSpeech.Editor`, `TextToSpeech.Tests`).
- **Layout:** the repository is the development project; only `Packages/com.arlorean.text-to-speech/` is installed, so it carries its own `LICENSE.md` (MIT) and `CHANGELOG.md`. Moving the folder kept every `.meta`, so asset GUIDs, and the references from existing actors and lines, didn't change.
- **Meta files:** every file in the package needs a committed `.meta`. A git package is read-only in the consumer's `Library/PackageCache`, where Unity ignores files without one.
- **Versions:** `package.json`'s `version` matches a `v…` git tag, so users can pin with `#v0.1.1`. `unity` is `6000.0`. The code uses nothing newer than Unity 6, but it is only tested on 6000.6.
- **Dependencies:** built-in modules only (audio, imgui, jsonserialize, uielements, unitywebrequest).
- **Tests:** the dev project lists the package under `testables` in `Packages/manifest.json`. Tests find their fixtures with `Path.GetFullPath("Packages/com.arlorean.text-to-speech/Tests/Editor/...")`, which Unity resolves for embedded and git-installed packages alike, rather than `Application.dataPath`.
- **What stays out of git:** `Library/`, `Temp/`, `Logs/`, `UserSettings/` (API keys and usage tally), generated `.csproj`/`.slnx`, IDE folders, `TextToSpeechBackups/`, and the sample content below.

## Sample content and licensing

*Dec 14, 2026.* The dev project's sample actors and lines (`Assets/Dialogue/`), the scene (`Assets/Scenes/`) and the clips generated while testing (`Assets/Audio/`) are git-ignored. They are committed only once the generated audio of **every** service used is known to be redistributable. The samples use all three services: nine Gemini takes, one Chirp 3 HD take and one Azure take, plus Gemini voice samples.

| Service | Redistribution of generated audio | Source |
| --- | --- | --- |
| Gemini API (free and paid tiers) | **Allowed.** "Google won't claim ownership over that content"; you're responsible for its use and for its use by anyone you share it with. No publishing restriction. The Prohibited Use Policy bars impersonating a real person and passing generated content off as human-made in order to deceive. | Gemini API Additional Terms (effective Mar 23, 2026), "Use of Generated Content"; Generative AI Prohibited Use Policy |
| Google Cloud TTS (Chirp 3 HD) | **Allowed.** "You can use the audio data files you create using Cloud Text-to-Speech in your applications or media", subject to the Cloud terms. Generated output must not be used to build competing models. | Cloud TTS quotas and limits page; Service Specific Terms (Apr 2, 2026), AI/ML use restrictions |
| Azure AI Speech (prebuilt neural voices) | **Unconfirmed.** Microsoft's AI Code of Conduct (v4.0) requires disclosing that voices are synthetic but says nothing about who owns output. The only "yes" found is a volunteer moderator's Microsoft Q&A answer. The Product Terms clause that would settle it could not be read. | Microsoft Enterprise AI Services Code of Conduct; Microsoft Q&A answer 12933078 (community) |

To publish the samples, either confirm the Azure output terms in the Microsoft Product Terms (Universal License Terms for Online Services, Microsoft AI Services), or remove the Azure take and its clip. Then un-ignore the three folders, and say in the README that the clips are AI-generated, naming the service and voice of each.

## Sources

- [Gemini API — speech generation (Gemini 3.8 TTS)](https://ai.google.dev/gemini-api/docs/speech-generation)
- [Gemini API — pricing and free tier](https://ai.google.dev/gemini-api/docs/pricing)
- [Google Cloud — Chirp 3 HD voices](https://docs.cloud.google.com/text-to-speech/docs/chirp3-hd)
- [Google Cloud — Text-to-Speech pricing](https://cloud.google.com/text-to-speech/pricing)
- [Google Cloud — Gemini-TTS on Cloud Text-to-Speech](https://docs.cloud.google.com/text-to-speech/docs/gemini-tts)
- [Azure AI Speech — pricing](https://azure.microsoft.com/pricing/details/cognitive-services/speech-services)
- [Azure AI Speech — quotas and limits](https://learn.microsoft.com/azure/ai-services/speech-service/speech-services-quotas-and-limits)
- [Azure AI Speech — text to speech REST API](https://docs.azure.cn/EN-US/cognitive-services/speech-service/rest-text-to-speech)
- [Gemini API Additional Terms of Service](https://ai.google.dev/gemini-api/terms)
- [Google Generative AI Prohibited Use Policy](https://policies.google.com/terms/generative-ai/use-policy)
- [Google Cloud Text-to-Speech — quotas and limits](https://docs.cloud.google.com/text-to-speech/quotas)
- [Google Cloud Service Specific Terms](https://cloud.google.com/terms/service-terms)
- [Microsoft Enterprise AI Services Code of Conduct](https://learn.microsoft.com/legal/ai-code-of-conduct)
- [Microsoft Q&A — Can audio generated with Azure Text-to-Speech be publicly redistributed?](https://learn.microsoft.com/answers/a/12933078) (community answer)
