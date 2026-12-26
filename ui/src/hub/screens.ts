/**
 * The Hub's five screens and every named Settings row (research 10 "Structure", DESIGN §12).
 * One list feeds the sidebar, Quick Find and the Settings page, so a row can't be findable
 * without existing, or exist without being findable.
 */
import { HANDS_FREE } from "../design/hotkeyCopy";
import type { IconName } from "../design/icons";

export type ScreenId = "dictations" | "dictionary" | "snippets" | "style" | "settings";

export interface Screen {
  id: ScreenId;
  label: string;
  icon: IconName;
  /** The one-line subtitle under the page title. */
  subtitle: string;
}

export const screens: readonly Screen[] = [
  { id: "dictations", label: "Dictations", icon: "dictations", subtitle: "Your last 50, kept on this PC. Audio is never saved." },
  { id: "dictionary", label: "Dictionary", icon: "dictionary", subtitle: "Names, jargon and spellings VoiceCtrl should always get right." },
  { id: "snippets", label: "Snippets", icon: "snippets", subtitle: "Say a short trigger and VoiceCtrl types the full text." },
  { id: "style", label: "Style", icon: "style", subtitle: "How your words read in each kind of app. One app can also be set differently." },
  { id: "settings", label: "Settings", icon: "settings", subtitle: "How VoiceCtrl listens, transcribes and looks. Changes apply straight away." },
];

export function isScreenId(value: string): value is ScreenId {
  return screens.some((s) => s.id === value);
}

/**
 * Where the Hub opens when the host asks for a place other than Dictations (the Overlay's "Add
 * an API key" opens Settings at the key row): `hub.html?screen=settings&row=api-key`. Anything
 * unknown opens Dictations as usual.
 */
export function startTargetFromQuery(search: string): { screen: ScreenId; row?: string } | null {
  const query = new URLSearchParams(search);
  const screen = query.get("screen");
  if (!screen || !isScreenId(screen)) return null;
  const row = query.get("row");
  return row ? { screen, row } : { screen };
}

export function screenById(id: ScreenId): Screen {
  const screen = screens.find((s) => s.id === id);
  if (!screen) throw new Error(`Unknown screen ${id}`);
  return screen;
}

export type SettingsGroup = "Dictation" | "Online and Offline" | "Sound and the bar" | "Privacy" | "App";

export const settingsGroups: readonly SettingsGroup[] = [
  "Dictation",
  "Online and Offline",
  "Sound and the bar",
  "Privacy",
  "App",
];

export interface SettingsRowInfo {
  /** Stable id: Quick Find lands on `rowDomId(id)`, and each Settings slice builds its row under it. */
  id: string;
  group: SettingsGroup;
  label: string;
  description: string;
  /** Other words people search with (research 10: aliases fix misses in code). */
  aliases?: readonly string[];
  /** False for a row shown only in some states (Other's address), which Quick Find can't land on. */
  findable?: false;
  /** Tucked into More settings, the folded group at the bottom of the page (4.1 · 44). */
  more?: true;
}

export const settingsRows: readonly SettingsRowInfo[] = [
  { id: "microphone", group: "Dictation", label: "Microphone", description: "Used for every Dictation. If it is unplugged, VoiceCtrl uses the Windows default.", aliases: ["mic", "input device"] },
  { id: "hotkey", more: true, group: "Dictation", label: "Bar key", description: "Double-tap it to show or hide the bar. Click the bar to talk.", aliases: ["hotkey", "shortcut", "double-tap", "overlay"] },
  { id: "trigger-key", group: "Dictation", label: "Talk keys", description: `Hold to talk and let go to paste. ${HANDS_FREE}`, aliases: ["trigger key", "hotkey", "push to talk", "hold to talk", "hands-free"] },
  { id: "rewrite-key", group: "Dictation", label: "Rewrite keys", description: "Hold, say what to change (“make this shorter”, “turn this into bullets”) and release. It rewrites the selected text, or your last Dictation if nothing is selected.", aliases: ["rewrite key", "rewrite", "edit by voice", "command", "translate", "second hotkey"] },
  { id: "saved-rewrites", group: "Dictation", label: "Saved rewrites", description: "Rewrite selected text with one key, or say its name with the Rewrite keys.", aliases: ["transform", "transforms", "polish", "prompt", "preset", "shortcut", "saved instruction"] },
  { id: "paste-again", group: "Dictation", label: "Paste Again", description: "Pastes your latest Dictation once more." },
  { id: "press-enter", more: true, group: "Dictation", label: "Press Enter", description: "End a Dictation with “press enter” to send it, e.g. in a chat.", aliases: ["send"] },
  { id: "paste-where-i-started", more: true, group: "Dictation", label: "Paste where I started", description: "Keep working while your words are processed. If you moved to another window, the text waits and goes in when you're back in the box you started in.", aliases: ["paste target", "waiting paste", "background paste"] },
  { id: "spoken-symbols", more: true, group: "Dictation", label: "Spoken symbols", description: "Say “slash”, “dot” or “comma” to type the symbol. When you're talking about the word itself, it stays a word. Say “literal” first to keep any of them as a word.", aliases: ["punctuation", "slash commands", "symbols", "comma", "period"] },
  { id: "learn-words", more: true, group: "Dictation", label: "Learn new words", description: "When you fix the spelling of a name right after it's pasted, it goes into your Dictionary. So do the words you added to spell-check in Windows, Office, Chrome or Edge. Each is marked Learned and you can remove it.", aliases: ["learned words", "auto add", "spell check", "custom dictionary", "suggestions", "suggest words"] },
  { id: "names-from-screen", group: "Dictation", label: "Names from screen", description: "Spells names right by looking at the window you're dictating into, like an email's To line or the chat you're in. Only the names are used, for that Dictation only. With Online they go along with your recording. Never password boxes or private windows.", aliases: ["context awareness", "screen context", "names", "spelling", "recipients", "privacy"] },
  { id: "mode", group: "Online and Offline", label: "Mode", description: "Auto uses Online when you are connected and Offline when you are not.", aliases: ["online", "offline", "auto"] },
  { id: "online-provider", group: "Online and Offline", label: "Online provider", description: "Online sends your audio and text only to the provider you pick. If it is busy, VoiceCtrl tries your other saved keys, then Offline.", aliases: ["gemini", "nvidia", "openai", "google", "groq", "openrouter", "ai provider"] },
  { id: "other-provider", group: "Online and Offline", label: "Address and model", description: "Any service that speaks OpenAI's chat API, like Groq or OpenRouter, with a model it offers.", findable: false },
  { id: "api-key", group: "Online and Offline", label: "API key", description: "Needed for Online. Stored on this PC only.", aliases: ["gemini key", "nvidia key", "openai key"] },
  { id: "online-model", group: "Online and Offline", label: "Model", description: "Used for Dictations and rewrites.", aliases: ["gemini model", "flash", "flash-lite", "gpt", "ai model"] },
  { id: "default-cleanup", group: "Online and Offline", label: "How polished", description: "How much of the “um”s and repeats to remove. One app can be set differently on the Style screen.", aliases: ["default cleanup", "cleanup", "as said", "word for word", "verbatim", "thorough", "filler words", "smart cleanup", "cleanup model", "local model", "language model", "ai cleanup", "qwen", "gemma"] },
  { id: "offline-models", group: "Online and Offline", label: "Offline models", description: "English is installed. A language pack adds more languages.", aliases: ["languages", "language pack"] },
  { id: "sound-cues", more: true, group: "Sound and the bar", label: "Sound Cues", description: "Soft tones when a Dictation starts, stops and pastes.", aliases: ["sounds"] },
  { id: "mute-other-audio", group: "Sound and the bar", label: "Mute Other Audio", description: "Pauses music and videos while you dictate and lowers other sound, then brings both back.", aliases: ["music", "volume"] },
  { id: "overlay-position", more: true, group: "Sound and the bar", label: "Bar position", description: "Where the bar sits. You can also drag it.", aliases: ["dock", "overlay position"] },
  { id: "always-show-overlay", more: true, group: "Sound and the bar", label: "Always show the bar", description: "Keeps a small, quiet VoiceCtrl mark on screen to click. Off: it appears only when you dictate.", aliases: ["handle", "always show the overlay"] },
  { id: "keep-dictations", group: "Privacy", label: "Keep Dictations", description: "Text only, on this PC. Audio is never saved to disk. A recording you cancel after 3 seconds is held in memory for 10 minutes so you can get its text back; None keeps nothing.", aliases: ["history", "retention", "cancelled recording"] },
  { id: "your-data", more: true, group: "Privacy", label: "Your data", description: "Dictionary, Snippets, Style and settings, as files.", aliases: ["data folder", "files"] },
  { id: "copy-diagnostics", more: true, group: "Privacy", label: "Copy diagnostics", description: "For reporting a problem on GitHub. Copies a log without your Dictations, keys or file names.", aliases: ["report a problem", "log", "bug"] },
  { id: "start-with-windows", more: true, group: "App", label: "Start VoiceCtrl with Windows", description: "Starts quietly by the clock when you sign in.", aliases: ["autostart", "startup"] },
  { id: "theme", group: "App", label: "Theme", description: "System follows Windows.", aliases: ["dark mode", "light mode", "appearance"] },
  { id: "automatic-updates", more: true, group: "App", label: "Automatic updates", description: "New versions download quietly and install the next time VoiceCtrl starts.", aliases: ["updates", "version"] },
];

/** The element id a Quick Find landing scrolls to and flashes. */
export function rowDomId(row: string): string {
  return `find-${row}`;
}
