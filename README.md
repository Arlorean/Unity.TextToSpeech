# Text to Speech for Unity

**Install from git URL:**

```
https://github.com/Arlorean/Unity.TextToSpeech.git?path=Packages/com.arlorean.text-to-speech
```

In Unity, open **Window › Package Manager**, click **+** › **Install package from git URL...**, paste the URL above and click **Install**. To pin a release, add its tag to the end, for example `...?path=Packages/com.arlorean.text-to-speech#v0.3.0`.

Or add this line to `dependencies` in your project's `Packages/manifest.json`:

```json
"com.arlorean.text-to-speech": "https://github.com/Arlorean/Unity.TextToSpeech.git?path=Packages/com.arlorean.text-to-speech#v0.3.0"
```

---

Editor tooling that voices your game's dialogue. Write each line once in **VOML**, a small SSML-like markup. Pick a voice. Click **Generate**. The tool translates the line for the chosen text-to-speech service, saves a WAV, imports it as an `AudioClip`, and keeps timed captions with every take.

- **Three services:** Google **Gemini TTS**, Google Cloud **Chirp 3 HD** and **Azure AI Speech** neural voices. Each actor keeps a voice for each service, so you can switch services to compare without losing settings.
- **Editor only:** nothing calls a TTS service from a player build. API keys stay on your machine and never go in `Assets/` or a build.
- **Every take is kept**, with a Unity-style unique name. Choose which take the game plays and go back to an earlier one at any time.
- **Timed captions:** each take records caption segments, which you can read at runtime through `DialogueLine.CaptionAt(time)`.
- **Metadata stays with the clip:** the markup, voice, model, captions and cost are written into the WAV itself, so a clip can be traced back to how it was made.
- **Cost estimates** appear before you generate, and the actual cost is recorded after.

## Requirements

- Unity 6 (developed and tested on 6000.6).
- An API key for at least one service:
  - **Gemini:** an API key from [Google AI Studio](https://aistudio.google.com/apikey).
  - **Chirp 3 HD:** a Google Cloud API key with the Text-to-Speech API enabled.
  - **Azure:** an Azure AI Speech resource key and its region.

## Getting started

1. Install the package from the git URL above.
2. Open **Edit › Project Settings › Text to Speech** and enter your API key(s). The page also has a button to test each connection.
3. Create a voice actor: **Assets › Create › Text to Speech › Voice Actor**. Choose its default service, then pick a voice from the filtered voice list. Use **▶ Play sample** to hear it.
4. Create a line: **Assets › Create › Text to Speech › Dialogue Line**. Set its actor, type the markup, and click **Generate & Play**.

The first time the tool runs, it creates a settings asset at `Assets/Settings/TextToSpeechSettings.asset`. It saves clips under `Assets/Audio/TextToSpeech/Generated/{model}/{voice}/`. You can change the output folder in Project Settings.

### API keys

Enter each key once, in **Project Settings › Text to Speech**, and click **Save**. On Windows the keys are kept in Windows Credential Manager for your Windows account, so every Unity project on the computer uses them.

On macOS and Linux they are kept per project in `UserSettings/TextToSpeechCredentials.json`. Unity's standard `.gitignore` already excludes `UserSettings/`.

## Writing lines in VOML

VOML is a small XML dialect modelled on SSML. Type it directly into a Dialogue Line. You don't need a root element. Write `&` as `&amp;` and `<` as `&lt;`. The editor reports unknown tags or attributes as errors, with the line and column.

```xml
<style name="whispering urgently">Wait... <pause len="short"/> did you hear that?</style>
<sound name="gasp"/> I told you <emph>never</emph> to come back.
The <phoneme ipa="ˈvæl.ɪ.ɡɑːr">Valigar</phoneme> are <prosody rate="slow">coming</prosody>.
```

To insert a tag, pick it from **\<Insert VOML Tag\>** above the markup. It goes in at the caret or replaces the selection, and a tag that applies to words goes around the selected ones. Hover over a tag to see what it does. The menu also lists what Gemini acts on without a tag: `...`, `--` and commas for hesitation, and CAPITALS for stress. Captions show those as typed.

Each service supports different things. A tag that a service can't use is dropped, and the editor shows a warning, so nothing fails silently.

| VOML | Gemini | Chirp 3 HD | Azure |
| --- | --- | --- | --- |
| `<pause len="short\|medium\|long"/>` or `ms="700"` | short/long pause | `<break>` | `<break>` |
| `<emph level="moderate\|strong">` | word in CAPITALS | louder (`<prosody volume>`) | `<emphasis>` |
| `<prosody rate pitch volume>` | style words ("speaking slowly") | `<prosody>` | `<prosody>` |
| `<style name degree>` | speaking-style prompt | dropped | `mstts:express-as` (some voices) |
| `<sound name="sigh\|laugh\|gasp\|…"/>` | `<sigh>`, `<laugh>`… | dropped | dropped |
| `<phoneme ipa="…">` | word as written | `<phoneme>` | `<phoneme>` |
| `<sub alias="…">` | alias text | `<sub>` | `<sub>` |
| `<say-as as="characters\|cardinal\|ordinal\|date">` | inner text | `<say-as>` | `<say-as>` |

Each line also has a plain-text **Direction** field for whole-line acting notes ("tired, bitter"). Gemini uses it as a style instruction. Azure uses it only when it names a style the voice supports. Chirp ignores it.

To see exactly what will be sent, open **Request preview** on the Dialogue Line inspector.

## Using lines at runtime

`VoiceActor`, `DialogueLine` and the take data are in the runtime assembly (`TextToSpeech.Runtime`), so your game can reference them directly:

```csharp
using TextToSpeech;
using UnityEngine;

public class SpeakLine : MonoBehaviour
{
    public DialogueLine line;
    public AudioSource source;

    void Start()
    {
        source.clip = line.currentClip;
        source.Play();
    }

    void Update()
    {
        var caption = line.CaptionAt(source.time);   // null between captions
        // show caption?.text in your subtitle UI
    }
}
```

## Menu commands

Under **Tools › Text to Speech**:

- **Generate Stale Lines in Selection** and **Generate All Stale Lines in Project** regenerate every line whose markup, direction, actor or voice has changed since its current take. An estimated total cost is logged first.
- **Smoke Test** speaks one short sentence on each configured service and saves nothing.
- **Embed Captions in Existing Clips** writes captions and metadata into clips that existing takes reference. It calls no service, and it backs up the output folder before it changes anything.

## Repository layout

This repository is a Unity project used to develop the package:

```
Packages/com.arlorean.text-to-speech/   the package (what the git URL installs)
  Runtime/                              ScriptableObjects your game can use
  Editor/                               markup parser, service backends, inspectors, settings
  Tests/Editor/                         edit-mode tests (VOML parser, translator golden files, ...)
Docs/Design.md                          design notes and decisions
```

The repository has no sample voice actors, lines or generated clips yet. They will be added once the right to redistribute audio from every service is confirmed; see [Sample content and licensing](Docs/Design.md#sample-content-and-licensing).

To run the tests, open the project in Unity and use **Window › General › Test Runner › EditMode**.

## License

[MIT](LICENSE.md) © Adam Davidson
