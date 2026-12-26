# VoiceCtrl

https://github.com/user-attachments/assets/86e94e06-7675-4aac-abbc-483ed068d581

**Talk instead of type, in any app on Windows.** Hold two keys, say it, let go: clean, punctuated text appears where your cursor is. Hold two other keys to rewrite what you've written, or to have an email written for you. It works online or fully offline, and it's free.

### [⬇ Download for Windows](https://github.com/aadershk/VoiceCtrl/releases/latest/download/VoiceCtrl-Setup.exe)

`VoiceCtrl-Setup.exe`, about 100 MB · Windows 10 (22H2) or 11 · free and open source

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/hub-dictations-dark.png">
  <img alt="The VoiceCtrl window, showing your latest Dictations and a line of your stats" src="docs/images/hub-dictations-light.png" width="820">
</picture>

## Install in 3 steps

1. **Download** [VoiceCtrl-Setup.exe](https://github.com/aadershk/VoiceCtrl/releases/latest/download/VoiceCtrl-Setup.exe) and open it.
2. **Windows will say "Windows protected your PC".** That's normal for a free app from a small developer: VoiceCtrl doesn't pay for a code-signing certificate. Click **More info**, then **Run anyway**.

   <img alt="Illustration of the blue Windows protected your PC box: click More info, then Run anyway" src="docs/images/smartscreen.png" width="420">

3. **Answer the one setup question:** should VoiceCtrl understand you **Offline** (recommended: it runs on your PC, needs no key and nothing leaves it) or **Online** (an AI provider you pick, with an API key; Gemini costs most people about $1 a month)? Offline is a one-time download of about 3.6 GB, which Setup sizes for your PC. You can change it any time. Setup then checks your microphone and lets you try your keys once.

That's it. VoiceCtrl sits by your clock, starts with Windows, and keeps itself up to date.

## How to use it

| Do this | What happens |
| --- | --- |
| **Hold Left Ctrl + Left Win** (the Talk keys), talk, let go | Your words are pasted where your cursor is, without the "um"s, with punctuation, set out for the app you're in. |
| Tap the Talk keys twice quickly | Hands-free: keep talking without holding anything. Tap once more to finish. |
| **Hold Left Win + Left Alt** (the Rewrite keys), say what to change | Rewrites the text you selected ("make this shorter", "turn this into bullets", "translate to Spanish"). Nothing selected? It changes your last Dictation. |
| In Gmail or Outlook, with nothing selected, **hold the Rewrite keys** and ask for an email | "Write an email to Mark thanking him for his time" becomes a full email. |
| **Win + Alt + P** or **Win + Alt + A** | Runs a saved rewrite on your selection (or your last Dictation): **Polish** and **AI prompt** come built in. You can also hold the Rewrite keys and just say its name, like "polish". Add your own in Settings. |
| **Esc** | Cancels the Dictation. |
| **Ctrl + Shift + V** | Pastes your last Dictation again. |
| **Double-tap Ctrl** (the Bar key) | Shows a small bar you can click to start and stop, if you'd rather not hold keys. |

You can change the keys in **Settings**.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/hub-settings-dark.png">
  <img alt="VoiceCtrl Settings: microphone, Talk keys, Rewrite keys and saved rewrites" src="docs/images/hub-settings-light.png" width="820">
</picture>

The VoiceCtrl window (click the icon by your clock) has five screens:

- **Dictations**: your recent Dictations, with a line of how many words you've dictated and the time that saved you.
- **Dictionary**: names and jargon it should always spell right. It also adds **Learned words** by itself, marked as learned, and you can remove each with one click.
- **Snippets**: say "my address", get the whole thing.
- **Style**: how your words read in each kind of app (personal chats, work chats, emails, documents). You can also set one app differently.
- **Settings**: the things people change are in sight. The rest are folded into **More settings**, like **Paste where I started** (keep working while your words are processed; they wait for the box you started in) and **Spoken symbols** (say "slash", "dot" or "comma" and get the symbol). Quick Find, above the screens, jumps to any of them.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/hub-style-dark.png">
  <img alt="The Style screen: how your words read in personal chats, work chats, emails and documents" src="docs/images/hub-style-light.png" width="820">
</picture>

---

## Privacy and what it connects to

- **Your voice is never saved to disk.** VoiceCtrl keeps only the text, on your PC, and you choose how much (Settings › Privacy › Keep Dictations). One exception, in memory only: a recording you cancel after more than 3 seconds is held for 10 minutes so you can get its text back.
- **No telemetry, no crash reports, no account.** If something goes wrong, Settings › More settings › **Copy diagnostics** copies a log without your Dictations, keys or file names, for you to paste into a [GitHub issue](https://github.com/aadershk/VoiceCtrl/issues).
- **What it connects to, and when:**
  - **Online** sends your audio to the AI provider you picked: Google Gemini, NVIDIA, OpenAI or another OpenAI-compatible service. It goes with the instructions that shape the text: your Dictionary words, your notes on how you write in an app, and the kind of app you're in (a chat, an email, a document), never the app's name. For a rewrite or an email request, the text it works on goes too. Nothing else is sent to them.
  - **Names from screen** (on by default) looks at the window you're dictating into, such as an email's recipients or the chat's name, and keeps only the names, to spell them right in that one Dictation. They are never saved, and with Online they go to your provider with the audio. Password boxes and private browser windows are never read. You can turn it off in Settings.
  - **Offline** and **Smart cleanup** download their models from Hugging Face (and llama.cpp from GitHub) once, when you set them up. Each file is checked against a fixed hash before it is used. After that, nothing leaves your PC.
  - **Updates** are checked on GitHub.
- **Learned words** stay on your PC. VoiceCtrl adds a word when you fix the spelling of a name right after it was pasted, or when you had already added it to spell-check in Windows, Office, Chrome or Edge. It never learns rewording or ordinary words.
- The numbers on the Dictations screen (words, time saved, speed) are counts kept on your PC, never your text.
- The window inside VoiceCtrl uses Microsoft's WebView2, which is told not to contact Microsoft.
- Your Dictionary, Snippets, Style and settings are plain files in `%LocalAppData%\VoiceCtrl`. Your API keys are stored there encrypted for your Windows account.

## Online or Offline

**Auto** (the default) uses Online when you're connected and Offline when you're not. You can pin either one in Settings › Online and Offline › Mode.

- **Online** is the most accurate. It needs an API key from one provider:
  - **Google Gemini** (recommended): create a key in [Google AI Studio](https://aistudio.google.com/apikey) and add $5 of prepaid credit under Billing. $5 lasts most people months. At $0 the key stops, so there's no surprise bill. Free keys also work, with lower limits and less privacy.
  - **NVIDIA**: a key from [build.nvidia.com](https://build.nvidia.com/settings/api-keys).
  - **OpenAI**: a key from [platform.openai.com](https://platform.openai.com/api-keys). This preset hasn't been tested with a real key yet.
  - **Other**: any service that speaks OpenAI's chat API, like Groq or OpenRouter, with its address and model.

  Settings › Online and Offline › **Model** picks the provider's model: the tested ones show what a month costs (Gemini Flash-Lite, the default, about $1; 3.6 Flash about $2), newer ones are marked Not tested, and a custom model is checked before it's saved.

  If your provider is busy, VoiceCtrl tries your other saved keys, then Offline, so a Dictation is never lost. OpenAI and Other cost more, so the first time one would step in, the pill asks before using it. When your credit or today's requests run out, Auto uses Offline and the status card says why and until when.
- **Offline** runs a speech model on your PC. English is a one-time download of about 632 MB. For other languages, add a language pack in Settings: **European** (25 languages, about 640 MB) or **All languages** (about 99 languages, about 1 GB, slower). A long Dictation is turned into text in pieces while you are still talking, so only the last piece is left when you let go.
- **Smart cleanup** makes Offline write like Online: it removes the "um"s, follows you when you change your mind mid-sentence, and sets out lists, using a small AI model on your PC. It only edits what you said, and anything it adds is thrown away. The model is about 3.0 GB to download. Tested in English.
- **How polished** decides how much gets tidied, in Setup and in Settings: **As said** (every word, "um"s and all, and no cleanup model to download), **Light** (takes out the "um"s), **Clean** (also fixes grammar, the default) and **Polished** (also tightens wordy sentences). Settings shows each level's wait on your PC. You can set one app differently on the Style screen.

## Coming from an older VoiceCtrl

- **From 4.0:** it updates itself the next time VoiceCtrl starts, or run `VoiceCtrl-Setup.exe` over it. Your Dictations, Dictionary, Snippets, Style and settings carry over. What changes:
  - **The Rewrite keys are now Left Win + Left Alt.** The first time you hold the old ones (Left Ctrl + Left Shift), the bar tells you so, once. If you had chosen your own keys, they stay.
  - **Your speech model is never swapped without asking.** What you have keeps working, and Settings offers 4.1's newer one, one click, with the download size. The newer English model makes about a fifth fewer mistakes.
  - **Smart cleanup moves to one lighter, faster model by itself.** If you had a Smart cleanup model, the new one (about 3.0 GB) downloads in the background, and the old one keeps working until then.
  - **How polished** replaces the cleanup level, the Smart cleanup switch and the model row.
  - **Profiles** are now apps you set differently on the Style screen. Nothing was removed.
  - **Learned words** replace word suggestions. If you had added a TypeSafe key for those, VoiceCtrl deletes it.
  - **"Your name"** under emails is gone: an email from a request ends at the sign-off and your email app adds your signature.
  - **Spoken symbols** replace 4.0's Spoken punctuation, which was off and Offline only. They are on, and work Online and Offline.
- **From version 3:** just run `VoiceCtrl-Setup.exe`. Your API key, Dictionary, Snippets, Profiles and Dictations carry over, and the Start menu shortcut and start-with-Windows setting move to the new version. Afterwards, delete the old folder you unzipped version 3 into. It isn't used any more.
- **From version 1 or 2:** first quit the old VoiceCtrl (right-click its icon by the clock › Quit), then run `VoiceCtrl-Setup.exe`.

## Uninstall

Windows Settings › Apps › Installed apps › **VoiceCtrl** › Uninstall. It asks whether to also delete your data (Dictionary, Snippets, Dictations, settings and downloaded models). That's unticked by default, so a reinstall picks up where you left off.

## FAQ

**Is it really free?** Yes. VoiceCtrl is free and open source (MIT). Online needs an API key from a provider; with Gemini that's about $1 a month for most people, from $5 of prepaid credit, and free keys also work with lower limits. Offline costs nothing at all.

**Why does Windows warn me when I install it?** The installer isn't signed with a paid certificate, so Windows doesn't recognise the publisher yet. Every update VoiceCtrl downloads is checked against its own signature before it's installed.

**Can I turn off automatic updates?** Yes: Settings › More settings › Automatic updates. New versions download quietly and install the next time VoiceCtrl starts.

**Which languages does it understand?** Online: most languages your provider supports. Offline: English, or 25 European languages or about 99 languages with a language pack.

**It pasted into the wrong place, or didn't paste.** Some windows (like ones running as administrator) block pasting. VoiceCtrl then copies the text and tells you to press Ctrl+V. Ctrl+Shift+V pastes your last Dictation again.

**Can I switch windows while it works?** Turn on **Paste where I started** in Settings › More settings. If you moved on, the text waits ("Ready for…" on the bar) and goes in when your cursor is back in the box you started in. VoiceCtrl never switches your window for you.

**How do I report a problem?** Open a [GitHub issue](https://github.com/aadershk/VoiceCtrl/issues) and paste what Settings › More settings › Copy diagnostics copies.

## Build it yourself

1. Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and [Node.js](https://nodejs.org/) 22 or newer.
2. Run `dotnet run --project src\VoiceCtrl`. The first build also installs and builds the interface in `ui\`.

Tests: `dotnet test` for the app, and `npm test` in `ui\` for the interface. The installer is built by `.github/workflows/release.yml`.

## Credits

Offline speech recognition uses NVIDIA's Parakeet models, Moondream's post-trained Parakeet Ultra for the European pack, and OpenAI's Whisper, through [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx). Smart cleanup runs Google's Gemma 4 model with [llama.cpp](https://github.com/ggml-org/llama.cpp). The installer and updates use [Velopack](https://github.com/velopack/velopack). Music in the video: "Happy Beats & Business Moves Vol. 10" by Sascha Ende ([ende.app](https://ende.app)), CC BY 4.0. Full details are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## License

MIT. See [LICENSE](LICENSE).
