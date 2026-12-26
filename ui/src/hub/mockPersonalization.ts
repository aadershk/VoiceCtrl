/**
 * The Dictionary and Snippets screens' fake host commands (spec §6), for `npm run dev`, Vitest and
 * the Playwright visual tests. The lists live in memory and start from the approved board's
 * sample data; the rules are a small copy of Core's PersonalizationLibrary, enough to reach every
 * state on the board. Core's own tests hold the real rules.
 */
import type { DictionaryEditError, DictionaryEntry, ExportResult, ImportResult, Snippet, SnippetEditError } from "../bridge/contracts.g";
import type { MockHost } from "../bridge/mock";

export const SAMPLE_WORDS: readonly DictionaryEntry[] = [
  { word: "Bluepeak", alsoHeardAs: ["blue peak"], learned: null },
  { word: "WebView2", alsoHeardAs: ["web view two"], learned: null },
  { word: "Aadersh", alsoHeardAs: [], learned: null },
  { word: "Keizersgracht", alsoHeardAs: ["kaiser gracht"], learned: null },
  { word: "NOI", alsoHeardAs: ["noy"], learned: null },
];

/** Two Learned words (4.1 · 22) on top of the sample: one fixed by hand, one from spell-check. */
export const LEARNED_WORDS: readonly DictionaryEntry[] = [
  { word: "Vedarth", alsoHeardAs: ["Vedart"], learned: "fix" },
  { word: "Schiphol", alsoHeardAs: [], learned: "spellCheck" },
  ...SAMPLE_WORDS,
];

export const SAMPLE_SNIPPETS: readonly Snippet[] = [
  { trigger: "my address", expansion: "Keizersgracht 123, 1015 CJ Amsterdam" },
  { trigger: "sign off", expansion: "Best regards,\nVedarth" },
  { trigger: "standup link", expansion: "https://meet.example.com/standup" },
  { trigger: "out of office", expansion: "Thanks for your message. I am out until Monday and will reply when I am back." },
];

export interface PersonalizationScenario {
  words?: readonly DictionaryEntry[];
  snippets?: readonly Snippet[];
  /** What Import answers: ok (the board's "12 words, 3 already there"), failed, or cancel. */
  importAs?: "ok" | "failed" | "cancel";
}

/** Reads a scenario from the page URL, e.g. `hub.html?words=empty&import=failed`. */
export function personalizationFromQuery(search: string): PersonalizationScenario {
  const q = new URLSearchParams(search);
  const scenario: PersonalizationScenario = {};
  if (q.get("words") === "empty") scenario.words = [];
  if (q.get("words") === "learned") scenario.words = LEARNED_WORDS;
  if (q.get("snippets") === "empty") scenario.snippets = [];
  const importAs = q.get("import");
  if (importAs === "ok" || importAs === "failed" || importAs === "cancel") scenario.importAs = importAs;
  return scenario;
}

const same = (a: string, b: string) => a.localeCompare(b, undefined, { sensitivity: "accent" }) === 0;
const phrases = (text: string) => text.split(",").map((p) => p.trim()).filter((p) => p.length > 0);
// Always a new array: the real host answers with fresh JSON, so React must never see the old one mutated.
const insertAt = <T>(list: readonly T[], index: number, item: T): T[] => {
  const at = Math.max(0, Math.min(index, list.length));
  return [...list.slice(0, at), item, ...list.slice(at)];
};

export function installPersonalizationMock(host: MockHost, scenario: PersonalizationScenario = {}): void {
  let words: DictionaryEntry[] = [...(scenario.words ?? SAMPLE_WORDS)];
  let snippets: Snippet[] = [...(scenario.snippets ?? SAMPLE_SNIPPETS)];

  const importResult = (added: number): ImportResult =>
    scenario.importAs === "failed"
      ? { outcome: "failed", added: 0, alreadyThere: 0, notAddedFull: 0, rejectedLines: [] }
      : scenario.importAs === "cancel"
        ? { outcome: "cancelled", added: 0, alreadyThere: 0, notAddedFull: 0, rejectedLines: [] }
        : { outcome: "imported", added, alreadyThere: 3, notAddedFull: 0, rejectedLines: [] };
  const exportResult = (count: number): ExportResult => ({ outcome: "exported", count, folder: "Downloads" });

  host.handle("dictionary.list", () => ({ entries: words }));
  host.handle("dictionary.save", ({ original, word, alsoHeardAs }) => {
    const trimmed = word.trim();
    const at = original === null ? -1 : words.findIndex((e) => same(e.word, original));
    let error: DictionaryEditError = "none";
    if (trimmed.length === 0) error = "wordMissing";
    else if (trimmed.length > 64) error = "wordTooLong";
    else if (trimmed.startsWith("#") || trimmed.includes("|")) error = "wordBadCharacter";
    else if (phrases(alsoHeardAs).length > 5) error = "heardAsTooMany";
    else if (words.some((e, i) => i !== at && same(e.word, trimmed))) error = "alreadyThere";
    if (error === "none") {
      // Like Core: an edit keeps a Learned word's mark; a word added by hand has none.
      const kept = words[at];
      const learned = kept && same(kept.word, trimmed) ? kept.learned : null;
      const entry = { word: trimmed, alsoHeardAs: phrases(alsoHeardAs), learned };
      words = at < 0 ? [entry, ...words] : words.map((e, i) => (i === at ? entry : e));
    }
    return { error, entries: words };
  });
  host.handle("dictionary.remove", ({ word }) => {
    const index = words.findIndex((e) => same(e.word, word));
    if (index >= 0) words = words.filter((_, i) => i !== index);
    return { index, entries: words };
  });
  host.handle("dictionary.restore", ({ entry, index }) => {
    if (!words.some((e) => same(e.word, entry.word))) words = insertAt(words, index, entry);
    return { entries: words };
  });
  host.handle("dictionary.import", () => {
    const result = importResult(12);
    if (result.outcome === "imported") {
      words = [...words, ...["Maya Ortiz", "Lisbon Ops", "Glide"].map((word) => ({ word, alsoHeardAs: [], learned: null }))];
    }
    return result;
  });
  host.handle("dictionary.export", () => exportResult(words.length));

  host.handle("snippets.list", () => ({ snippets }));
  host.handle("snippets.save", ({ original, trigger, expansion }) => {
    const trimmed = trigger.trim();
    const at = original === null ? -1 : snippets.findIndex((s) => same(s.trigger, original));
    let error: SnippetEditError = "none";
    if (trimmed.length === 0) error = "triggerMissing";
    else if (trimmed.length > 64) error = "triggerTooLong";
    else if (trimmed.startsWith("#") || trimmed.includes("=")) error = "triggerBadCharacter";
    else if (snippets.some((s, i) => i !== at && same(s.trigger, trimmed))) error = "alreadyThere";
    if (error === "none") {
      const snippet = { trigger: trimmed, expansion: expansion.trim() };
      snippets = at < 0 ? [snippet, ...snippets] : snippets.map((s, i) => (i === at ? snippet : s));
    }
    return { error, snippets };
  });
  host.handle("snippets.remove", ({ trigger }) => {
    const index = snippets.findIndex((s) => same(s.trigger, trigger));
    if (index >= 0) snippets = snippets.filter((_, i) => i !== index);
    return { index, snippets };
  });
  host.handle("snippets.restore", ({ snippet, index }) => {
    if (!snippets.some((s) => same(s.trigger, snippet.trigger))) snippets = insertAt(snippets, index, snippet);
    return { snippets };
  });
  host.handle("snippets.import", () => {
    const result = importResult(5);
    if (result.outcome === "imported") snippets = [...snippets, { trigger: "brb", expansion: "be right back" }];
    return { ...result, alreadyThere: result.outcome === "imported" ? 0 : result.alreadyThere };
  });
  host.handle("snippets.export", () => exportResult(snippets.length));
}
