/**
 * The Saved rewrites' fake host commands (4.1 · 19), for `npm run dev`, Vitest and the Playwright
 * visual tests: a rough stand-in for Core's SavedRewriteList and the host's key listening. The
 * list lives in the Settings mock's Dictation view, so every change goes out as settings.dictation.
 */
import type { MockHost } from "../bridge/mock";
import type { DictationSettingsView, SavedRewriteEditError, SavedRewriteKey, SavedRewriteKeyCapture, SavedRewriteView } from "../bridge/contracts.g";

/** "builtIn": the two every install starts with. "mockup": the signed-off board's four. "full": ten.
 *  "taken": another app owns Polish's key. "none": all removed. */
export type SavedRewritesSample = "builtIn" | "mockup" | "full" | "taken" | "none";

const winAlt = (keyLabel: string): SavedRewriteKey => ({ modifiers: ["Win", "Alt"], keyVk: keyLabel.charCodeAt(0), keyLabel });

const POLISH: SavedRewriteView = {
  name: "Polish",
  instruction:
    "Make it clearer and easier to read: fix grammar, cut filler and repeats, and put things in a sensible order. Keep my meaning, my tone and every fact, name and number. Add nothing.",
  key: winAlt("P"),
  keyTaken: false,
};

const AI_PROMPT: SavedRewriteView = {
  name: "AI prompt",
  instruction:
    "Turn it into a clear prompt for an AI assistant: the goal first, then the context, then any limits or requirements as a short list. Keep every detail I gave and invent none. Write the request itself, never an answer to it.",
  key: winAlt("A"),
  keyTaken: false,
};

const MOCKUP_EXTRAS: SavedRewriteView[] = [
  { name: "Client email", instruction: "Make it a short, polite email to a client. Keep every date and number.", key: winAlt("E"), keyTaken: false },
  { name: "Dutch", instruction: "Translate it into Dutch. Keep names and numbers as they are.", key: null, keyTaken: false },
];

export function sampleSavedRewrites(sample: SavedRewritesSample): SavedRewriteView[] {
  switch (sample) {
    case "none":
      return [];
    case "mockup":
      return [POLISH, AI_PROMPT, ...MOCKUP_EXTRAS];
    case "taken":
      return [{ ...POLISH, keyTaken: true }, AI_PROMPT];
    case "full":
      return [
        POLISH,
        AI_PROMPT,
        ...MOCKUP_EXTRAS,
        ...["Shorter", "Friendlier", "Bullets", "Formal", "Summary", "Fix spelling"].map((name) => ({
          name,
          instruction: `${name}: rewrite it that way and keep every fact.`,
          key: null,
          keyTaken: false,
        })),
      ];
    case "builtIn":
      return [POLISH, AI_PROMPT];
  }
}

/** Core's PasteAgainKey.ModifierOrder: the chips read the same whichever was pressed first. */
const MODIFIER_ORDER = ["Win", "Ctrl", "Alt", "Shift"];
const MAX_REWRITES = 10;
const MAX_NAME = 30;
const MAX_WORDS = 60;

const chips = (key: SavedRewriteKey) => [...key.modifiers, key.keyLabel];
const sameChord = (a: readonly string[], b: readonly string[]) => a.length === b.length && a.every((k) => b.includes(k));
const words = (text: string) => text.trim().split(/\s+/).filter(Boolean).length;

function check(name: string, instruction: string): SavedRewriteEditError {
  if (name.trim().length === 0) return "nameMissing";
  if (name.trim().length > MAX_NAME) return "nameTooLong";
  const count = words(instruction);
  return count === 0 ? "instructionMissing" : count > MAX_WORDS ? "instructionTooLong" : "none";
}

/** Another rewrite has the name or the key, or the key is Paste Again's. */
function clash(view: DictationSettingsView, except: number | null, name: string, key: SavedRewriteKey | null): SavedRewriteEditError {
  const others = view.savedRewrites.filter((_, i) => i !== except);
  if (others.some((r) => r.name.trim().toLowerCase() === name.trim().toLowerCase())) return "nameTaken";
  if (key && (sameChord(chips(key), view.pasteAgain) || others.some((r) => r.key && sameChord(chips(r.key), chips(key))))) return "keyInUse";
  return "none";
}

export interface SavedRewritesMockDeps {
  view: () => DictationSettingsView;
  save: (patch: Partial<DictationSettingsView>) => void;
  /** The Settings mock's key listening, shared so one capture ends another. */
  listen: <T>(onKeys: (keys: string[], finish: (result: T) => void) => void, cancelled: T) => Promise<T>;
  /** Paste Again's rules: modifiers plus one key, as sideless chips, or a hint. */
  acceptChord: (keys: string[]) => string[] | string;
}

export function installSavedRewritesMock(host: MockHost, { view, save, listen, acceptChord }: SavedRewritesMockDeps): void {
  host.handle("settings.saveSavedRewrite", ({ index, name, instruction, key }) => {
    const current = view();
    const error = check(name, instruction);
    if (error !== "none") return { error };
    if (index !== null && (index < 0 || index >= current.savedRewrites.length)) return { error: "notFound" as const };
    if (index === null && current.savedRewrites.length >= MAX_REWRITES) return { error: "full" as const };
    const clashing = clash(current, index, name, key);
    if (clashing !== "none") return { error: clashing };
    const saved: SavedRewriteView = { name: name.trim(), instruction: instruction.trim(), key, keyTaken: false };
    const list = [...current.savedRewrites];
    if (index === null) list.push(saved);
    else list[index] = saved;
    save({ savedRewrites: list });
    return { error: "none" as const };
  });

  host.handle("settings.removeSavedRewrite", ({ index }) => {
    save({ savedRewrites: view().savedRewrites.filter((_, i) => i !== index) });
    return null;
  });

  // Undo: back in its place, without its key if something else took that meanwhile.
  host.handle("settings.restoreSavedRewrite", ({ index, name, instruction, key }) => {
    const current = view();
    if (current.savedRewrites.length >= MAX_REWRITES) return { error: "full" as const };
    if (clash(current, null, name, null) === "nameTaken") return { error: "nameTaken" as const };
    const back: SavedRewriteView = { name, instruction, key: clash(current, null, "", key) === "none" ? key : null, keyTaken: false };
    const list = [...current.savedRewrites];
    list.splice(Math.min(index, list.length), 0, back);
    save({ savedRewrites: list });
    return { error: "none" as const };
  });

  host.handle("settings.captureSavedRewriteKey", ({ index }) =>
    listen<SavedRewriteKeyCapture>(
      (keys, finish) => {
        const accepted = acceptChord(keys);
        if (typeof accepted === "string") {
          host.emit("settings.captureHint", { message: accepted });
          return;
        }
        const current = view();
        const other = current.savedRewrites.find((r, i) => i !== index && r.key && sameChord(chips(r.key), accepted));
        if (sameChord(accepted, current.pasteAgain) || other) {
          host.emit("settings.captureHint", {
            message: other ? `That's the key for “${other.name}”. Choose another key.` : "That's your Paste Again key. Choose another key.",
          });
          return;
        }
        const keyLabel = accepted[accepted.length - 1]!;
        const modifiers = MODIFIER_ORDER.filter((m) => accepted.slice(0, -1).includes(m));
        finish({ key: { modifiers, keyVk: keyLabel.charCodeAt(0), keyLabel }, warning: null });
      },
      { key: null, warning: null },
    ),
  );
}
