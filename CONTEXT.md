# VoiceCtrl

A Windows voice dictation utility: hotkey-triggered recording, transcription, cleanup, and paste at the cursor.

## Language

**Dictation**:
One full cycle of recording, transcription, cleanup, and paste, from trigger-start to trigger-stop. Its text is a Dictation too in everything people read ("Copy latest Dictation").
_Avoid_: Recording, session, Transcription (in user text; 4.1 · 43)

**Transcription**:
The text produced from a Dictation's audio, after cleanup. A code name only: people read "Dictation" for it (4.1 · 43).
_Avoid_: Output, result; Transcription in user text

**Cancel**:
Throwing a Dictation in progress away, with Esc or the Overlay's X: nothing is pasted, and the Esc that cancels is not passed on to the app underneath. A recording of up to 3 seconds is simply dropped. A longer one is kept, in memory only, as a **Cancelled recording**, so an accidental Esc loses nothing: the pill offers Undo, which transcribes and pastes it after all (ADR-0004). Nothing is kept when Keep Dictations is None, for a rewrite by voice, or for a recording with no sound in it.
_Avoid_: Abort, stop (stop ends recording and goes on to transcribe)

**Cancelled recording**:
A recording of more than 3 seconds that was cancelled, kept in memory only, never on disk, for 10 minutes or until VoiceCtrl quits. It is listed on the Dictations screen with "Recover text" (transcribed then, never before, and added to the Dictations like any other), and offered on the pill as Undo for a few seconds after the Cancel. It shares the Failed Dictations' list and its cap of five, and becomes an ordinary Failed Dictation if a recovery fails.
_Avoid_: Discarded recording (nothing is discarded until the window ends)

**Recording limit**:
No recording runs longer than 20 minutes. The pill says "Under a minute left to record" at 19 minutes; at 20 the recording ends as if the user had finished it, so its text is transcribed and pasted, or kept for Retry if that fails, and never lost.
_Avoid_: Timeout (that is the transcription request's own, much longer, wait)

**Failed Dictation**:
A Dictation whose transcription did not succeed (no internet, timeout, service error). Its audio is kept in memory only, until a Retry succeeds, the user dismisses it, or VoiceCtrl quits; it is never written to disk. (A Cancelled recording is kept the same way, for 10 minutes.)
_Avoid_: Lost dictation, error

**Retry**:
Transcribing a Failed Dictation's kept audio again, from the Overlay or the Dictations screen, in the current Mode or explicitly Offline when the offline model is installed.

**Paste Again**:
Pasting the most recent Transcription at the cursor once more, from its own key combination or a Dictations row. Only ever the last Transcription or the chosen row, never a new Dictation.
_Avoid_: Repaste, paste last (as a name)

**Paste target**:
The text box a Dictation's text goes into. Normally it is wherever the cursor is when the text is ready; with **Paste where I started** on it is the text box the cursor was in when the Dictation began, so the user can work elsewhere while it is processed.
_Avoid_: Focus, cursor (the cursor may have moved on)

**Paste where I started**:
An opt-in switch (Settings, Dictation; off by default, 4.1) that makes the Paste target the box the Dictation began in. VoiceCtrl never changes the user's window for it. If the user is still in that box when the text is ready, it pastes as usual. If they moved on, the text becomes a **Waiting paste**. Old-style plain text boxes that accept text in the background get it right away. Rewrite by voice is not held: if the user left the window, nothing is replaced and the result is kept for Paste Again. An Email request behaves like a Dictation.
_Avoid_: Jump back, refocus (VoiceCtrl never switches windows for it)

**Waiting paste**:
A Dictation's text held for its Paste target because the user had moved to another window when it was ready. The pill stays up saying "Ready for <app>" until the cursor is back in that box, and then the text goes in. In a chat app it waits for the chat it began in, where the app names the open chat in its window title (Slack, Teams, Discord, browser chats); WhatsApp doesn't, so there it goes into whichever chat is open (owner, 4.1, ticket 28). Press Enter is not sent on a Waiting paste. The user sends it. Several can wait at once, each for its own box. Esc ends the wait. If the box is gone (window closed, box removed), nothing is pasted, the pill says it couldn't find where the user started, and either way the text is kept for Paste Again.
_Avoid_: Queued paste, deferred paste

**Press Enter**:
An opt-in spoken ending ("press enter") that makes VoiceCtrl strip the phrase and send Enter after pasting, e.g. to send a chat message. Only honoured at the very end of a Dictation. Off by default.
_Avoid_: Send It, auto-send

**Sound Cues**:
Short sounds marking a Dictation's start, stop and completion. Off by default.

**Mute Other Audio**:
While a Dictation is recording, music and videos that Windows' media controls reach pause, and every other app's audio is lowered to a low level (audio already that quiet is left alone). Both come back afterwards; lowered levels come back even after a crash. On by default.
_Avoid_: Ducking (fine in code, not in UI copy)

**Mode**:
The transcription backend a Dictation uses: Auto, Online, or Offline.
_Avoid_: Backend, engine

**Transcribing while you talk**:
How Offline keeps a long Dictation's wait short (4.1): the recording is cut at pauses into **pieces** of 20 to 26 seconds, each piece becomes text while the person is still talking, and only the last one is left when they let go. Where Smart cleanup runs, a long Dictation's text is cleaned a **part** at a time the same way (a part ends at a sentence, never inside a spoken list or before a spoken correction), and the paste layout is applied once to the whole. A pause with nobody speaking is not turned into text. A Retry cuts the recording in the same places. Online sends the whole recording after the release, as before.
_Avoid_: streaming, live text (nothing is shown while the person talks)

**Overlay**:
The floating bar shown on screen for the duration of a Dictation, tracking mic level. Hidden when idle, unless the user turns on "Always show the bar" in Settings; it then rests as a small grey handle above the taskbar that becomes the Ready logo tile on hover. Overlay is the code name; people read "the bar" ("Bar position", 4.1 · 43).
_Avoid_: Recording bar, widget, notch; Overlay in user text

**Bar key**:
The key whose double-tap shows or hides the bar. Defaults to Ctrl; user-configurable. Never starts or stops a Dictation by itself — see Talk keys. `Hotkey` in code. Setup and the empty Dictations screen don't mention it (4.1 · 43); Settings does.
_Avoid_: Hotkey (in user text: keys are named by what they do, 4.1 · 43), Talk keys (a distinct, separate key), Trigger Style (retired term, see below)

**Talk keys**:
A second key or combination (one to three keys), distinct from the Bar key, that starts and stops a Dictation hands-free. `TriggerKey` in code. A tap does what clicking the Overlay's mic does — starts recording if the bar is visible and idle, stops/transcribes if recording. Holding it starts a Dictation immediately from any state (even with the bar hidden) and stops, transcribes, and hides on release (see Hold-to-Talk). On by default as Left Ctrl + Left Win (the user can change or remove it; a Trigger Key settings never stored reads as this default, one removed on purpose stays off). The Bar key's double-tap behavior is unaffected either way.
_Avoid_: Trigger Key (4.0's name), Hotkey, Trigger Style (retired term, see below)

**Hold-to-Talk**:
The hold gesture on the Talk keys: press and hold to start a Dictation at the key press (no hold delay, so the first words are kept), release to stop, transcribe, and paste, then hide the Overlay. A press shorter than half a second is a tap and does nothing, silently: no cue, no message, the audio dropped. Pressing the keys twice within half a second of the first press locks the recording on hands-free (the Overlay shows the Listening look plus a padlock); the next press, the Overlay's tick or Esc ends it. People read it one way everywhere (Setup, the empty Dictations screen, Settings): "Tap the talk keys twice to talk hands-free. Tap once more to finish." The Rewrite keys drop a tap the same way but never lock.

_Retired: "Trigger Style" (a single Double-Tap-or-Hold-to-Talk choice) no longer describes the app — the Bar key and Talk keys are independent, and the Talk keys's tap/hold gestures both live at once, not as alternatives._

**Personalization**:
The user's standing customizations that shape every Dictation's output: the Dictionary, Snippets, and Profiles.
_Avoid_: Settings, preferences

**Dictionary**:
The user's list of names, jargon, and product spellings used to correct Transcriptions.

**Learned word**:
A Dictionary word VoiceCtrl adds on its own, without asking, for one of two reasons. Either the user fixed the spelling of one misheard name or term by hand right after it was pasted, or the user had already added the word to spell-check in Windows, Word, Chrome or Edge. Rewording, rewrites and fixes to ordinary words are never learned. A Learned word is marked as learned and can be removed with one click. Once removed, it is not learned again (owner, 4.1).
_Avoid_: Auto-learning, Suggestion (4.0's Dictionary Suggestions, which asked before adding, were removed in 4.1)

**Names from screen**:
At a Dictation's start, VoiceCtrl looks at the window being dictated into (the box and what that window shows, such as an email's recipients or the chat's name) and keeps only the names and terms, which spell that one Dictation like Dictionary words. They are never saved, and with Online only the names go along with the recording. Password boxes and private browser windows are never read. On by default, with a switch (owner, 4.1).
_Avoid_: Context awareness (Wispr's name), screen names (reads as a username)

**Snippet**:
A spoken shorthand (`trigger = expansion`) that expands during cleanup.
_Avoid_: Shortcut, macro (Macro collides with OS-level text expanders; Shortcut collides with the keys)

**App kind**:
Which of six kinds of app a Dictation lands in, each with its own built-in layout and, but for AI prompts, its own Style, Online and Offline alike. **Email** (Outlook, Thunderbird, Gmail and Outlook in a browser): Email Layout. **Work chat** (Slack, Teams, Google Chat) and **Personal chat** (WhatsApp, Telegram, Signal, Messenger, Discord), and their web versions: written like a typed text, one paragraph in a Personal chat and short paragraphs by topic in a Work chat. **Document** (Word, Notion, OneNote, Obsidian, Google Docs): full sentences in paragraphs, a spoken heading on its own line. **AI prompt** (Cursor, VS Code, terminals, Claude Code, ChatGPT, Claude, Gemini): several requests or steps as a list, technical terms kept exactly. **Other**: clean sentences. A list the speaker spells out is a list in every kind. A desktop app is known by its process; a browser by the site its window title names, matched on the PC and never logged or sent. The Style screen can move an app to another kind, and a Profile overrides any part of it.
_Avoid_: category, style (a Style is what a kind's text reads like, not the kind)

**Style**:
How a Transcription reads in a kind of app: its capitals, closing punctuation and register, chosen per App kind on the Style screen, or for one app in its Profile, which wins. **Formal** writes contractions out ("I will") and casual words formally ("yes", "going to") and keeps full stops; **Casual** drops the full stop that closes a line; **Very casual** does that and starts sentences lowercase, while "I" and names keep their capitals; **Excited** ends sentences with "!". Defaults: Casual for Work chat and Personal chat, Formal for Email, Document and Other. AI prompts have none, so their words and capitals stay as said. Done in code on either engine's text after the layout, so Online, Offline and a message too short for Smart cleanup read alike; As said keeps every word, so there Formal changes no words. Never adds content.
_Avoid_: Tone (a Profile's old free-text field, now How I write here), register

**Profile**:
The per-application override of Style, How I write here, Formatting, Cleanup Level, and Email Layout, keyed on the foreground process. An app with no Profile falls through to the defaults (e.g. How polished, chosen in Settings) and then to its App kind's built-in treatment. Since 4.1 · 45 the Hub never says "Profile": people **set an app differently** on the Style screen, where the app shows inside its App kind's card, and Formatting and Email Layout read as one **Laid out as** choice (Email, Document, Chat, AI prompt, Plain); profiles.json is unchanged. A new install starts with none.

**How I write here**:
A Profile's short free-text note for the model about that one app ("keep it to one line", "bullet my updates"), up to 200 characters. It replaced the Profile Editor's Tone box (ticket 56): a Profile's old Tone text shows here and moves here when the Profile is saved. Rule 4 (never add content) still wins over it.

**Tone**:
A Profile's old free-text field for how casual or formal a Transcription reads, superseded by Style and How I write here. Still honoured in a hand-written profiles.json; "none" there turns the app's built-in tone hint off. Never a live control on the Overlay.
_Avoid_: Tone Switcher (retired term, see below)

**Formatting**:
A Profile's field controlling structure: structured (an AI prompt's lists), prose (a chat message's paragraph), paragraphs (a document's), or none. Unset, it follows the App kind.

**Smart cleanup**:
Offline's text editing step: after the speech model and the plain rules, a small language model on this PC follows spoken corrections, sets out lists, removes fillers the rules miss, and applies a Profile's Tone, Formatting and Email Layout, as Online does in its one pass. It edits what was said and never adds to it: its answer is checked word by word against the transcript, and anything it adds or answers is thrown away and the rule-cleaned text is pasted instead. On by default, but it does nothing until its model, **Standard** (Gemma 4 E2B), is downloaded. Standard is the only model since 4.1 · 79 (owner: Better's gain was almost negligible, 4.1 · 75 measured Standard at 97.9% of it, lighter and faster): **Better** (Qwen3-4B) and 4.0's Standard (Qwen3-1.7B) are retired. A PC that has one keeps it cleaning while Standard downloads in the background, then its files are deleted (a delete that fails is retried at the next start), and the Updated card says so once. Settings has no switch for it since 4.1 · 44: How polished decides, As said turning it off and the other levels on (downloading the model once its size is agreed), and the line under How polished says it tidies on this PC; a settings file with it off keeps it off. It costs seconds after the talk keys are released; at Light, none on a short, plain sentence. At Clean and Polished it reads every Dictation of five words or more and fixes grammar (wrong tense or verb form, agreement, pronoun case, a missing small word): the check lets a word change form ("go" to "went") and small grammar words come, go or swap, never a "not", a new content word, name or number (owner, 4.1 · 86). Casual words ("gonna", "ain't") stay as said in a chat app and become standard English elsewhere (owner, 4.1 · 86). How long it may take comes from this PC's measured speed: a long Dictation is cleaned a part at a time while it is spoken (Transcribing while you talk) and waits at most about 4 seconds after the release for the rest, Polished 8 (owner, 4.1 · 76; 4.1 · 16's 8 seconds before); text it can't clean in that time gets the **lighter cleanup**, the rules' text, and the pill says so the first time. A spoken correction may take up to 20 seconds, since without the model the text would say the wrong thing. A short sentence that holds a Spoken symbol word still goes to it, so the model can judge symbol or word (4.1). When the PC's memory is nearly full the model still tidies and the pill warns once that cleanup may get lighter; when it is critically short, so loading or keeping the model could hang the PC, the model isn't started (a loaded one is let go once idle) and Dictations get the lighter cleanup until memory frees up, the pill saying so once (owner, 4.1 · 66).
_Avoid_: AI cleanup, rewrite (rewriting selected text is a separate feature, see Rewrite by voice), Better (retired)

**Typical laptop**:
The PC VoiceCtrl is built for since 4.1 (owner, 2026-12-15): 16 GB of memory, no graphics card, 4–8 cores, with Chrome tabs and Teams or Outlook already open and about half the memory in use. On it, the How polished level Setup picks (usually Clean) pastes within about 4 s of the release for Dictations of any length; Polished may take longer. Benches emulate it on a stronger PC (4.1 · 75's harness).
_Avoid_: low-end PC, slow PC (it is the common case, not the edge)

**Spoken symbol**:
A punctuation mark or symbol said by name ("comma", "question mark", "open bracket", "slash research", "config dot json", "dash dash force", "at sign") and written as its character, in every App kind, Online and Offline (4.1). Whether the word is meant as the symbol is judged from the sentence: "the comma is missing" keeps its words. Long names ("forward slash", "at sign") are always the symbol. Short words are the symbol only where they read as code: "slash" at the start, between two words, in a path, or naming a real command (several words joined with hyphens, "slash code review" → `/code-review`); "at" only inside an email address; "dot" before a file type or in an address. Online, Gemini judges; Offline, Smart cleanup judges and fixed rules decide when it can't run, keeping the word when unsure. Saying "literal" first keeps the word ("literal slash"), and Restore original gives back the words as said. A Dictation that is a slash command keeps it lowercase with no closing full stop, and a terminal never gets a closing full stop added. Replaces 4.0's Spoken punctuation, which was off and Offline only; it is now one Settings switch, on.
_Avoid_: voice command (a Spoken symbol is text, not an action), spoken punctuation (the 4.0 name, sentence marks only)

**Rewrite by voice**:
Holding the **Rewrite keys** (Left Win + Left Alt unless changed; 4.0's default was Left Ctrl + Left Shift), saying what to do to a text ("make this shorter", "turn this into bullets", "translate to Dutch") and letting go: the result replaces the text. The text is the selection, or the last Dictation when nothing is selected; in an email app with nothing selected the instruction may instead be an **Email request**. Saying only a **Saved rewrite**'s name runs that Saved rewrite instead. Online, Gemini hears the instruction and applies it in one call; Offline, the speech model writes the instruction down and the Smart cleanup language model applies it (about 3 s, longer for a long text). Unlike Smart cleanup it is meant to change words, so there is no word check: what bounds it is that the text before is kept as the **Original** (Restore original) and the paste is one undo step. A rewrite that is too slow, unusable or fails leaves the text as it was. Selecting and replacing go through the clipboard and the keyboard like a paste, so it cannot reach an app running as administrator.
_Avoid_: Command Mode (Wispr Flow's name), voice edit (a 4.1 idea: editing by voice while dictating)

**Saved rewrite**:
A rewrite instruction written once, with a name, that runs without saying it (4.1): pressing its own key, an ordinary chord like Paste Again's (Win + Alt + P), or holding the **Rewrite keys** and saying just its name ("Polish", "use AI prompt"). It rewrites the selection, or the last Dictation when nothing is selected, exactly as a **Rewrite by voice** with that instruction would, and is never an **Email request**. Polish and AI prompt come built in; the user can change or remove them and keep up to ten in Settings, Dictation, under the Rewrite keys (a name up to 30 characters, an instruction up to 60 words, a key or none). Never run on its own: only the key or the name starts one. The pill names it while it works and then offers "See what changed", which opens the Dictation on the Dictations screen with the text before and after side by side; the text before is the Dictation's **Original**. A key another app already holds can't work, and Settings says so.
_Avoid_: transform, preset, prompt (AI prompt is one Saved rewrite, not the feature), shortcut (the key is only one way to run it)

**Rewrite keys**:
The held key or combination (one to three keys, like the Talk keys) that starts a rewrite by voice. On by default as Left Win + Left Alt (4.1 · 43), which Windows gives nothing to on its own and which never switches the keyboard language, so it warns on no PC. Saved rewrites run with Win + Alt + a letter and Windows has a few Win + Alt shortcuts, so the hold begins only after 150 ms: another key before then makes it a shortcut, with no pill and no paused music, and another key during the hold throws the recording away. A 4.0 install still on 4.0's default (Left Ctrl + Left Shift) moves to Win + Alt, and the first time its owner holds Ctrl + Shift after the update the pill says "Rewrite is now Left Win + Left Alt", once. Ctrl + Shift chosen on purpose keeps 4.0's timing: a quick tap does nothing, so Windows' language switch still works. Rewrite keys never stored read as the default; ones removed on purpose stay off. Never the Bar key or the Talk keys.
_Avoid_: Rewrite key (one word per thing: the keys, like Talk keys), Trigger Key (that dictates)

**Original**:
The text of a Dictation before Smart cleanup edited it (or, for a rewrite by voice or a **Saved rewrite**, the text before it was rewritten), kept beside the edited text for as long as the Dictation is kept. "See what changed" on the Dictations screen shows it beside the edited text, the cut and new words marked, with Restore original to put it back. Absent when Smart cleanup left the text alone. Online keeps one too: Gemini returns what was said beside the edited text in the same call, only when it changed more than punctuation and capitals. An Online Dictation over 20 seconds has none: asked for both, Gemini kept only the first part of a long Dictation's words (owner, 2026-12-07, 4.1 · 42).

**Engine record**:
An off-by-default setting in settings.json. Its Settings switch was removed in 4.1 · 44; a file that has it on keeps recording. While on, each Offline Dictation leaves one entry in `engine-record.json` under the data root: whether the check for mis-heard words ran, the `wrong -> right` word pairs it applied, why Smart cleanup's answer was refused (the kind only), whether the built-in vocabulary rewrote a word (the pair), time spent on the language model and the total time. Never the Dictation, its Original, an app name or a window title. Stays on this PC, keeps the last 500 entries, is added to Copy diagnostics (pairs scrubbed like a setting's value) only while on, and is deleted when turned off. Made for the trial (VED-77); it ships in the app.
_Avoid_: telemetry, analytics (nothing is sent anywhere)

**Cleanup Level**:
How aggressively filler words and disfluencies are removed: verbatim (nothing removed), light, standard, or aggressive, the names settings.json stores. People see them as **How polished**: As said, Light, Clean and Polished (4.1 · 43), the same names in Settings, Setup and on an app set differently. Set app-wide in Settings (Clean by default), whose one How polished row shows each level's wait on this PC (4.1 · 44), and on Setup's Offline step, which shows the same waits and preselects Clean, never Polished; As said needs no Smart cleanup model, so Setup downloads none for it. Overridable per app as a Profile field.

**Email Layout**:
Laying a Transcription out as an email: the greeting on its own line, the body in short paragraphs, the sign-off and the sender's name on their own lines, a blank line between each part. Structural only: it never invents content, and uses a greeting, sign-off or name only if one was spoken (an Email request, below, is the one exception). On by default in email apps (App kind) and off elsewhere; a Profile can turn it either way. The greeting and sign-off lines are set in code on either engine's text; the paragraphs come from Gemini Online, and Offline from Smart cleanup once it is installed.
_Avoid_: Shape (the pre-v4 working name)

**Email request**:
An instruction said while holding the **Rewrite key** with nothing selected in an email app (App kind Email, Email Layout on) that asks for a new email rather than an edit: "write an email to Mark thanking him for his time", "reply to Ben saying Tuesday works", "tell my landlord the rent will be late". VoiceCtrl writes the whole email and pastes it at the caret: the greeting to the person the request names (no one named: "Hello,"), a body written by Gemini Online or the Smart cleanup model Offline, and the email Style's sign-off, with no name under it: the email app adds the user's signature (4.1 · 45, owner; "Your name" was cut). Plain dictation is never read for requests, so dictated words are never rewritten (owner, 2026-10-20). With the key held, the instruction is heard first and told apart from an edit in code: one that names a text ("make it shorter", "translate this") or opens with an edit verb stays an edit of the last Dictation, as before; one that opens with an order to write, reply, tell or email someone is a request. A guard refuses a body that adds a number, date, day, name, link, verse or the model's own voice the request did not give; then, or when the model is too slow, nothing is pasted and the pill says so. The pill says "Writing email" while it writes. The words said are the Dictation's **Original**, and the email is one paste in the app's undo. The one exception to "never adds content" (ADR-0005).
_Avoid_: compose mode, AI email, smart reply, Instruct (Wispr Flow's name)

_Retired: "Tone Switcher" (a live click-to-cycle control on the Overlay for changing Tone mid-Dictation) — cut in favor of keeping the Overlay minimal and out of the way; Tone is a Profile Editor-only setting now, same as Formatting and Cleanup Level._

**Hub**:
The persistent window, opened from the tray, housing Dictations, the Personalization editors (Dictionary Editor, Snippet Editor, Profile Editor), and Settings. Added alongside the existing Settings and Personalize tray entries, not replacing them — the tray's "Settings..." entry still opens `.env` directly in Notepad as a raw fallback. Only exists in memory while open.
_Avoid_: Dashboard, Command Center

**Quick Find**:
The sidebar's own search box, always visible above the nav items, that jumps to any Hub screen or named Settings row by typing part of its name — a navigation aid, not a content search. Distinct from the Dictations screen's "Search Dictations" box, which searches dictation text and never leaves the Dictations screen.
_Avoid_: Search (ambiguous with Search Dictations), Command Palette (heavier connotation than this is)

**More settings**:
The folded group at the bottom of Settings (4.1 · 44), closed each time Settings opens, holding the rows people rarely change: Bar key, Press Enter, Paste where I started, Spoken symbols, Learn new words, Sound Cues, Bar position, Always show the bar, Your data, Copy diagnostics, Start with Windows and Automatic updates. Inside, they keep their groups. Quick Find opens it and lands on the row. The 12 rows left in sight are the ones people change.
_Avoid_: Advanced (nothing in it is for experts)

**Dictations**:
The Hub screen listing the user's recent Dictations (text, timestamp and the app it went into, never audio), kept according to Retention, searchable, with Copy and Paste Again. A Failed Dictation also appears here with Retry until it succeeds or is dismissed, and a Cancelled recording with Recover text. Renamed from History.
_Avoid_: History, Transcript log, history dashboard

**Retention**:
How long Dictations are kept: the last 50 (default), the last 24 hours, or none. Labelled "Keep Dictations" in Settings. None also means no Cancelled recording is kept and no Stats strip counts.
_Avoid_: History settings

**Stats strip**:
The one quiet line under the Dictations screen's subtitle: words dictated, time saved against typing at 40 words a minute, and speaking speed (4.1 · 24). The counts (words said, seconds recorded, start date; no text, no app names) are kept apart from the Dictations, so they outlive Retention's last 50. Retention None deletes them and stops counting; Clear all sets them back to zero. Rewrites aren't counted, since their words weren't said. Took the place of the 4.0 "Home/stats" idea; there is no Home screen.
_Avoid_: Home, Insights, dashboard, streak

**Settings**:
The Hub screen for app-wide configuration: the Bar key, Talk keys and Rewrite keys, and the existing transcription Mode and Gemini API key (previously `.env`-only, edited via Notepad). Distinct from Personalization (Dictionary, Snippets, Profiles), which shapes Transcription output rather than app behavior.

**Theme**:
The Hub and Setup window's Light, Dark, or System appearance selection, set in Settings. System follows the OS theme live while the Hub is open. Also drives the tray's right-click context menu's colors, resolved fresh each time it opens rather than tracked live. Distinct from Mode (the transcription backend), from Ink & Ember (the visual language Theme is a setting within), and from the taskbar's own light/dark state below, which Theme has no say over.
_Avoid_: Mode (collides with transcription Mode)

**Taskbar theme**:
Windows' own light/dark state for the taskbar specifically (`SystemUsesLightTheme`), independent of both Theme above and the apps' light/dark default (`AppsUseLightTheme`) — Windows lets a user run a light taskbar with dark apps, or vice versa, via Custom personalization mode. Exists only to pick which tray icon asset (light- or dark-taskbar tint) renders correctly against the current taskbar; it is not a user-facing setting and has no Light/Dark/System picker of its own.
_Avoid_: Theme (this is a different axis Theme doesn't control)

**Ink & Ember**:
The app's visual language from v4.0. Both Themes share one layout, one type system and one set of shapes; switching Theme changes only colour. Light is warm cream and charcoal (the ember); Dark is the cool ink of the logo's tile (the ink). The coral of the logo's bars is the single accent in both. Surfaces are soft and rounded, and the Hub gives the latest Transcription one editorial moment. The Overlay stays a compact, quiet bar whose level meter echoes the logo's three bars. The exact typefaces, colours and scales are implementation choices tracked in specs, not part of this definition.
_Avoid_: Quiet Ledger (the pre-v4 visual language it replaces), Warm Signal, Quiet Signal (candidate directions it was assembled from)
