<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme/hero-dark.png">
  <img alt="VoiceCtrl. Talk instead of type. Voice dictation for Windows: free, open source, and able to run entirely on your PC. You say: um so can we move the review to Tuesday, no wait, Wednesday at three, and uh ask Priya to bring the budget numbers. It types: Can we move the review to Wednesday at 3, and ask Priya to bring the budget numbers?" src="docs/images/readme/hero-light.png" width="100%">
</picture>

<div align="center">

### [⬇ Download for Windows](https://github.com/aadershk/VoiceCtrl/releases/latest/download/VoiceCtrl-Setup.exe)

Windows 10 (22H2) or 11 · about 100 MB · no account

[Compare](#how-it-compares) · [Install](#install) · [Use it](#use-it) · [How it works](#how-it-works) · [How it was built](#how-it-was-built) · [User guide](docs/USER_GUIDE.md)

</div>

Most dictation apps send your voice to the cloud, and many charge every month.

**VoiceCtrl is our free, open source answer.** Hold two keys, say what you mean and let go. Clean text appears in whatever app you're using. Choose Offline and your words never leave your PC.

https://github.com/user-attachments/assets/86e94e06-7675-4aac-abbc-483ed068d581

## How it compares

[Voice Arena](https://huggingface.co/datasets/VoiceArena/Dictation_Dataset) is an independent benchmark of dictation apps. It asks the question that matters when you dictate: **could you send this as it is, or would you have to fix something first?**

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme/bench-dark.png">
  <img alt="Dictations ready to send with nothing to fix: Superwhisper S2 90%, Wispr Flow 87%, Willow Voice 78%, Gemini 3.5 Transcribe 77%, VoiceCtrl Online 66%, ChatGPT Dictation 65%, VoiceCtrl Offline 60%, Cursor 56%, Fluid Speech Pro 50%, Apple Dictation 35%. VoiceCtrl Offline, Fluid Speech Pro and Apple Dictation run on the device; the others use the cloud." src="docs/images/readme/bench-light.png" width="100%">
</picture>

- **Running only on your PC, VoiceCtrl scores above both on-device apps in the benchmark**, Apple Dictation and Fluid Speech Pro.
- **Online, it's level with ChatGPT's dictation.**
- **When something does need fixing, it's small.** Fewer than 1 in 100 characters need a change.

| | VoiceCtrl | Wispr Flow |
| --- | --- | --- |
| **Price** | Free | $15 a month for Pro, or a free plan with a weekly word limit |
| **Where your voice goes** | Nowhere with Offline, or to the AI provider you pick | Wispr's cloud |
| **Open source** | Yes, MIT | No |
| **Ready to send, nothing to fix** | 60% Offline, 66% Online | 87% |

<sub>We ran VoiceCtrl 4.1 ourselves on the 151 public recordings, with default settings and one AI judge. The other scores are the benchmark's own, from Mac apps and a panel of five judges. [Every score and the full method](docs/EVALUATION.md#against-other-dictation-apps). Prices checked in December 2026.</sub>

## Install

1. **Download** [VoiceCtrl-Setup.exe](https://github.com/aadershk/VoiceCtrl/releases/latest/download/VoiceCtrl-Setup.exe) and open it.
2. If Windows shows **"Windows protected your PC"**, click **More info**, then **Run anyway**.

   <img alt="The blue Windows protected your PC box: click More info, then Run anyway" src="docs/images/smartscreen.png" width="420">

3. **Choose how it should work.** Setup does the rest and lets you try it.

| | Offline | Online |
| --- | --- | --- |
| **Runs** | On your PC, even without internet | With Gemini, NVIDIA, OpenAI or another provider |
| **Costs** | Nothing | Your provider's price, about $1 a month for most people on Gemini |
| **Needs** | A one-time download of about 3.6 GB | An API key from the provider |

There's no telemetry, and your voice is never saved to disk. See [everything VoiceCtrl connects to](docs/USER_GUIDE.md#privacy-and-what-it-connects-to).

## Use it

| Do this | And this happens |
| --- | --- |
| **Hold Left Ctrl + Left Win**, talk, let go | Your words appear at the cursor, set out for the app you're in |
| **Tap those keys twice** | Hands-free: talk as long as you like, then tap once to finish |
| **Select text, hold Left Win + Left Alt**, and say what to change | "Make this shorter", "turn this into bullets", "translate to Spanish" |
| **In an email, hold Left Win + Left Alt** and ask | "Write an email to Mark thanking him for his time" |

It also learns your names and jargon, saves snippets, and writes differently in chat than in email. The [user guide](docs/USER_GUIDE.md) covers it all.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/hub-dictations-dark.png">
  <img alt="The VoiceCtrl window, showing your latest dictations and a line of your stats" src="docs/images/hub-dictations-light.png" width="100%">
</picture>

---

## How it works

A small language model is quick enough for an ordinary laptop, but it can also change what you meant. So in VoiceCtrl it only suggests an edit, and plain code checks the edit before you see it.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme/pipeline-dark.png">
  <img alt="The model edits, code decides. 1 Listen: a speech model writes down your words while you are still talking. 2 Correct: rules handle the ums, names, jargon and symbols. 3 Edit: a small language model fixes grammar, lists and changes of mind. 4 Check: a guard compares the edit with what you said, word by word. If they are still your words, the edited text is pasted. If something changed, the text from step 2 is pasted." src="docs/images/readme/pipeline-light.png" width="100%">
</picture>

| Part | Built with |
| --- | --- |
| Speech to text | NVIDIA Parakeet Unified 0.6B (int8) on sherpa-onnx |
| Editing | Gemma 4 E2B (4-bit) with a drafter model, on llama.cpp |
| Hardware | Processor only, no graphics card |
| App | .NET 8 and C#, with React and TypeScript screens in WebView2 |

[Architecture](docs/ARCHITECTURE.md) follows one dictation through the code, step by step.

## How it was built

VoiceCtrl was developed through an **AI development lifecycle**: the discipline of a normal software project, with coding agents doing most of the implementation.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/readme/lifecycle-dark.png">
  <img alt="AI development lifecycle. People decide: research and user testing, decision records, specs as Linear tickets. Coding agents build: one ticket and one isolated branch, code and tests together, a pull request with evidence. Gates prove: CI with tests, types and audits, evals for accuracy and speed, human sign-off and a signed release. What real use shows becomes the next ticket." src="docs/images/readme/lifecycle-light.png" width="100%">
</picture>

- **Tests on every change.** [CI](https://github.com/aadershk/VoiceCtrl/actions/workflows/ci.yml) runs more than 3,000 automated tests, including screenshot tests of the interface, plus type checks and dependency audits.
- **Evals for every model, prompt and rule.** Changes are tuned on one set of cases and checked on another. [Evaluation](docs/EVALUATION.md)
- **A release that proves itself.** [The pipeline](.github/workflows/release.yml) signs each update, then installs it, updates it, tries a tampered copy and uninstalls it on a clean Windows machine. A person publishes it.

### Decisions worth reading

| Decision | Why | Result |
| --- | --- | --- |
| [Guard every Offline edit](docs/EVALUATION.md#the-guard) | A model that rewrites you is worse than one that does nothing | Tuned by re-judging 924 saved answers: 36 more good edits get through, each one read and confirmed |
| [Transcribe while you talk](docs/adr/0006-offline-decodes-pause-cut-pieces-while-talking.md) | Waiting until the end makes long dictations slow | Half of the benchmark's recordings were ready within 2.4 seconds of the last word |
| [Speculative decoding](docs/EVALUATION.md#speed) | Rewrites have to feel instant without a graphics card | Median model time fell from 1.74 to 0.78 seconds, with the same tests passing |
| [Write emails only on request](docs/adr/0005-email-requests-are-written.md) | Guessing intent from free speech goes wrong in both directions | None of 30 ordinary edits was mistaken for an email request |

## Build it yourself

With the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and [Node.js](https://nodejs.org/) 22 or newer:

```
dotnet run --project src\VoiceCtrl
```

Run the tests with `dotnet test`, and `npm test` in `ui\`.

## Credits

Made by [Aadersh Kalyanasundaram](https://github.com/aadershk) and [Vedarth Mittal](https://github.com/VedarthMittal). Found a problem? [Open an issue](https://github.com/aadershk/VoiceCtrl/issues).

Built on NVIDIA's Parakeet, Moondream's Parakeet Ultra, OpenAI's Whisper and Google's Gemma 4, running on [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) and [llama.cpp](https://github.com/ggml-org/llama.cpp), with installs and updates by [Velopack](https://github.com/velopack/velopack). Video music: "Happy Beats & Business Moves Vol. 10" by Sascha Ende ([ende.app](https://ende.app)), CC BY 4.0. Full details: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

[MIT licence](LICENSE)
