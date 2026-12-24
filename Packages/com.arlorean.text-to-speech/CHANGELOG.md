# Changelog

All notable changes to this package are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the package uses
[Semantic Versioning](https://semver.org/).

## [0.3.0] - 2026-12-24

### Added
- **\<Insert VOML Tag\>** beside **Markup (VOML)** on the Dialogue Line inspector: a menu of common tags, each with a tooltip saying what it does. It inserts at the caret, or replaces the selection; a tag that applies to words goes around the selected ones. The menu also has what Gemini acts on without a tag: `...`, `--`, a comma and CAPITALS. One undo takes it out again.

## [0.2.1] - 2026-12-23

### Fixed
- Clicking in an API key field puts the caret where you clicked.

## [0.2.0] - 2026-12-23

### Changed
- On Windows, API keys are kept in Windows Credential Manager, so each is entered once for every Unity project on the computer. Keys saved by an earlier version are not carried over: enter them again in **Project Settings › Text to Speech**.
- A key is saved when you click **Save**, not as you type.

### Removed
- Environment variables are no longer read for API keys.

## [0.1.1] - 2026-12-14

### Changed
- The package is renamed `com.arlorean.text-to-speech` (it was `com.arlorean.texttospeech`) to match the naming of the other `com.arlorean.*` packages. Install it with `?path=Packages/com.arlorean.text-to-speech`. If you installed 0.1.0, remove that package before adding this one.

## [0.1.0] - 2026-12-14

First public release.

### Added
- `VoiceActor` and `DialogueLine` assets, with VOML markup (pauses, emphasis, prosody, style, sounds, phonemes, `sub` and `say-as`).
- Backends for Gemini TTS, Google Cloud Chirp 3 HD and Azure AI Speech. Each backend has its own translator, voice catalog and cost estimate.
- Filtered voice pickers and a **Play sample** button on the Voice Actor inspector.
- **Generate**, **Generate & Play**, take history and a **Request preview** on the Dialogue Line inspector.
- Timed captions for every take, which the game reads with `DialogueLine.CaptionAt(time)`.
- Clip metadata in every generated WAV: markup, voice, captions and cost.
- **Project Settings › Text to Speech**: API keys (per machine, or from environment variables), connection tests, output folder, pause lengths and prices.
- **Tools › Text to Speech** menu commands: generate stale lines, smoke test, and embed captions in existing clips.
- Install from a git URL: the tool is a UPM package at `Packages/com.arlorean.texttospeech`.
