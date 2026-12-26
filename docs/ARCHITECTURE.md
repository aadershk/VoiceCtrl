# Architecture

VoiceCtrl is one Windows app. It listens for a key, records, turns speech into text, tidies the text and pastes it into whatever app has the cursor. This page follows that path and shows where each step lives in the code.

## The parts

| Part | What it does | Where |
| --- | --- | --- |
| **Host** | A .NET 8 app: tray icon, keyboard hook, windows, single instance, updates | [`src/VoiceCtrl`](../src/VoiceCtrl) |
| **Core** | Everything that decides something: audio, engines, cleanup, pasting, settings | [`src/VoiceCtrl.Core`](../src/VoiceCtrl.Core) |
| **Interface** | React and TypeScript, shown in WebView2: the main window, Setup, the bar and the tray panel | [`ui`](../ui) |
| **Bridge** | Typed messages between the two. The TypeScript types are generated from the C# contracts | [`Bridge`](../src/VoiceCtrl.Core/Bridge), [`BridgeTypegen`](../tools/BridgeTypegen) |
| **Language model server** | llama.cpp's `llama-server`, a child process that listens on this PC only | [`LlamaServerModel.cs`](../src/VoiceCtrl.Core/Transcription/LlamaServerModel.cs) |

Core has no windows of its own, so it is tested without a screen, a microphone or a model.

## A dictation, Offline

```mermaid
sequenceDiagram
    participant U as You
    participant R as Recorder
    participant S as Speech model
    participant T as Rules and dictionary
    participant M as Language model
    participant G as Guard
    participant P as Paste
    U->>R: hold the keys and talk
    loop at each pause, after 20 to 26 s
        R->>S: one piece of audio
        S->>T: words
        T->>M: finished sentences
        M->>G: edited sentences
    end
    U->>R: let go
    R->>S: the last piece
    S->>T: words
    T->>M: what is left, if there is time
    M->>G: edited text
    G->>P: the edit, or the rules' text
    P->>U: text at the cursor
```

1. **Record.** [`WasapiAudioRecorder`](../src/VoiceCtrl.Core/Audio/WasapiAudioRecorder.cs) keeps the audio in memory. [`PauseCutter`](../src/VoiceCtrl.Core/Audio/PauseCutter.cs) picks where to cut: inside a pause, or at the quietest moment if there is none.
2. **Recognise.** [`LocalTranscriptionClient`](../src/VoiceCtrl.Core/Transcription/LocalTranscriptionClient.cs) runs the speech model on the processor through sherpa-onnx, one piece at a time, while you talk. English uses Parakeet Unified, the European pack Parakeet Ultra, and the all-languages pack Whisper large-v3-turbo.
3. **Correct with rules.** [`DictionaryCorrector`](../src/VoiceCtrl.Core/Personalization/DictionaryCorrector.cs) snaps near-misses onto your own words, first by spelling, then by sound. [`BuiltInVocabulary`](../src/VoiceCtrl.Core/Personalization/BuiltInVocabulary.cs) does the same for well-known names and jargon. [`SpokenSymbolRules`](../src/VoiceCtrl.Core/Transcription/SpokenSymbolRules.cs) turns "slash" and "dot" into characters.
4. **Decide whether to ask the model.** [`SmartCleanupGate`](../src/VoiceCtrl.Core/Transcription/SmartCleanupGate.cs) looks at the text and the chosen level. A model that isn't asked costs no time and can't change a word.
5. **Edit.** [`SmartCleanupEngine`](../src/VoiceCtrl.Core/Transcription/SmartCleanupEngine.cs) sends the rules, a few worked examples and the text to Gemma 4 E2B.
6. **Check.** [`SmartCleanupGuard`](../src/VoiceCtrl.Core/Transcription/SmartCleanupGuard.cs) compares the answer with the words that were heard, and accepts or rejects it with a reason.
7. **Lay out.** [`PasteLayout`](../src/VoiceCtrl.Core/Transcription/PasteLayout.cs) sets the text out for the kind of app: greeting and sign-off lines in an email, numbered lists, short paragraphs in a chat. Offline and Online share this step.
8. **Paste.** [`ClipboardPasteInjector`](../src/VoiceCtrl.Core/Injection/ClipboardPasteInjector.cs) pastes, and [`PasteLanding`](../src/VoiceCtrl.Core/Injection/PasteLanding.cs) reads the box back to confirm that the text arrived.

## What the guard allows

The language model is treated as an editor, never an author. The guard compares words, not characters:

- **Allowed:** dropping fillers and repeats, following "no wait, make that…", punctuation, lists, grammar fixes, and mending a word the recogniser garbled by a letter or two.
- **Refused:** new content words, dropped names or numbers, an answer to what was dictated, and the model's own preamble.

Each rule has a limit. For example, a grammar fix may touch at most two words in a row, and the total allowed grows with the length of the text. On a refusal the rules' text is pasted, so there is always text to fall back on. Emails written on request have [their own guard](../src/VoiceCtrl.Core/EmailRequests/EmailGuard.cs): it lets ordinary new words through, but no number, date, name or link that you didn't give.

## Keeping it fast on any PC

- **Measured, not assumed.** After the model is installed, a speed check times it on this PC, and every real answer keeps that figure current ([`CleanupSpeed`](../src/VoiceCtrl.Core/Transcription/CleanupSpeed.cs)). Work that can't finish in time isn't started.
- **A fixed wait.** After you let go, cleanup of a long dictation has 4 seconds, or 8 on the Polished level.
- **The right level for the PC.** [`PolishFit`](../src/VoiceCtrl.Core/Transcription/PolishFit.cs) recommends a level from the measured speed and the memory.
- **Speculative decoding.** A 98 MB drafter model and the text's own word sequences propose the next words, and the main model confirms them.
- **Instructions kept ready.** The model's instructions are read once and saved, so a request only adds your words. The text for a rewrite is read in while you are still speaking.
- **Speech first.** When both models would compete for the processor, the language model waits for the speech model.
- **Memory aware.** When the PC is critically short of memory, the language model is released and the rules carry on alone ([`SmartCleanupService.Memory`](../src/VoiceCtrl.Core/Transcription/SmartCleanupService.Memory.cs)).

## Online

Online sends the whole recording, plus instructions that fit the app you're in, in one request to the provider you picked. Gemini has its own client, and NVIDIA, OpenAI and other services share one for OpenAI-compatible chat. If a provider is busy, [the chain](../src/VoiceCtrl.Core/Online/ProviderChainClients.cs) moves to your next saved key, then to Offline.

## When something goes wrong

| What happens | What VoiceCtrl does |
| --- | --- |
| The model adds or drops words it shouldn't | The guard refuses it and the rules' text is pasted |
| The model is slow, stops or isn't installed | The rules' text is pasted |
| One piece of audio fails to decode | The whole recording is decoded after you let go |
| The online provider is busy or out of credit | The next saved provider is tried, then Offline |
| Everything fails | The recording is kept in memory, and one click tries again |
| The text can't be pasted | It's put on the clipboard and the bar tells you |
| You cancel by accident | A recording over 3 seconds can be recovered for 10 minutes, from memory only |

## Data and privacy

- Audio stays in memory and is never written to disk.
- Dictations, dictionary, snippets and settings are plain files in `%LocalAppData%\VoiceCtrl`.
- API keys are encrypted for your Windows account.
- Password boxes and private browser windows are never read.
- VoiceCtrl runs without administrator rights.

The full list of connections is in the [user guide](USER_GUIDE.md#privacy-and-what-it-connects-to).

## From commit to your PC

[CI](../.github/workflows/ci.yml) runs the .NET tests, the interface's type checks, unit tests and screenshot tests, and dependency audits. [The release workflow](../.github/workflows/release.yml) has four separate jobs:

1. **Package:** test, build and pack the installer.
2. **Sign:** write an ed25519-signed manifest for the package. This is the only job that can read the signing key.
3. **Verify:** on a clean Windows machine, install the app, update it from the previous public release, offer it an update that was changed after signing to confirm it's refused, and uninstall it.
4. **Publish:** upload a draft release, which a person reviews and publishes.

The app checks the same signature before it installs an update ([`ReleaseSigning`](../src/VoiceCtrl.Core/Updates/ReleaseSigning.cs)).

## Decision records

- [ADR 1](adr/0001-native-ui-no-webview.md) and [ADR 2](adr/0002-native-hub-title-bar.md): the native interface of versions 1 to 3, replaced by ADR 3
- [ADR 3](adr/0003-webview2-ui-supersedes-0001.md): one .NET host, every screen in WebView2
- [ADR 4](adr/0004-cancelled-recordings-are-kept-briefly.md): cancelled recordings can be recovered for 10 minutes
- [ADR 5](adr/0005-email-requests-are-written.md): emails are written only on request
- [ADR 6](adr/0006-offline-decodes-pause-cut-pieces-while-talking.md): Offline decodes in pieces while you talk
