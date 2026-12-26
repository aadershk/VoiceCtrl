/**
 * "See what changed" (4.1 · 19): the words a Saved rewrite, a rewrite by voice or Smart cleanup cut,
 * changed or added, for the changes card's Before and After columns.
 *
 * A longest common subsequence over words. Words are matched without case and without the
 * punctuation at their edges, so "draft" becoming "draft." or "sections" becoming "Sections" reads as
 * that word changing, not as one word cut and another added.
 */

export type DiffMark = "same" | "cut" | "new";

export interface DiffPart {
  text: string;
  mark: DiffMark;
}

export interface WordDiff {
  /** The text before, with what was cut marked. */
  before: DiffPart[];
  /** The text after, with what is new marked. */
  after: DiffPart[];
  /** How many places lost words, had words changed, or gained words. Neighbouring words are one place. */
  cut: number;
  changed: number;
  added: number;
}

interface Token {
  word: string;
  /** The whitespace after the word, kept so line breaks survive. */
  space: string;
  /** What two words are matched by. */
  key: string;
}

type Op =
  | { kind: "same"; a: Token; b: Token }
  | { kind: "soft"; a: Token; b: Token }
  | { kind: "cut"; a: Token }
  | { kind: "new"; b: Token };

/** Past this many word pairs the middle isn't searched for common words: it is shown as one change. */
const CELL_LIMIT = 1_000_000;

const EDGE_PUNCTUATION = /^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$/gu;

function tokenize(text: string): Token[] {
  const tokens: Token[] = [];
  for (const match of text.trimStart().matchAll(/(\S+)(\s*)/g)) {
    const word = match[1]!;
    // A word that is all punctuation (a dash, a bullet) is matched as itself.
    tokens.push({ word, space: match[2]!, key: word.toLocaleLowerCase().replace(EDGE_PUNCTUATION, "") || word });
  }
  return tokens;
}

/** The longest common subsequence of `a` and `b` by key, as the steps that turn one into the other. */
function align(a: Token[], b: Token[]): Op[] {
  const step = (x: Token, y: Token): Op => (x.word === y.word ? { kind: "same", a: x, b: y } : { kind: "soft", a: x, b: y });

  // Equal ends need no search, and keep the search small.
  let start = 0;
  while (start < a.length && start < b.length && a[start]!.key === b[start]!.key) start++;
  let endA = a.length;
  let endB = b.length;
  while (endA > start && endB > start && a[endA - 1]!.key === b[endB - 1]!.key) {
    endA--;
    endB--;
  }

  const head = a.slice(0, start).map((x, i) => step(x, b[i]!));
  const tail = a.slice(endA).map((x, i) => step(x, b[endB + i]!));
  const midA = a.slice(start, endA);
  const midB = b.slice(start, endB);
  const n = midA.length;
  const m = midB.length;

  const middle: Op[] = [];
  if ((n + 1) * (m + 1) > CELL_LIMIT) {
    midA.forEach((x) => middle.push({ kind: "cut", a: x }));
    midB.forEach((y) => middle.push({ kind: "new", b: y }));
    return [...head, ...middle, ...tail];
  }

  // lcs[i * (m + 1) + j]: the longest common run of midA from i and midB from j.
  const width = m + 1;
  const lcs = new Uint16Array((n + 1) * width);
  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) {
      lcs[i * width + j] =
        midA[i]!.key === midB[j]!.key ? lcs[(i + 1) * width + j + 1]! + 1 : Math.max(lcs[(i + 1) * width + j]!, lcs[i * width + j + 1]!);
    }
  }

  let i = 0;
  let j = 0;
  while (i < n || j < m) {
    if (i < n && j < m && midA[i]!.key === midB[j]!.key) {
      middle.push(step(midA[i++]!, midB[j++]!));
    } else if (j >= m || (i < n && lcs[(i + 1) * width + j]! >= lcs[i * width + j + 1]!)) {
      // Cuts before additions, so a replaced word reads as cut-then-new.
      middle.push({ kind: "cut", a: midA[i++]! });
    } else {
      middle.push({ kind: "new", b: midB[j++]! });
    }
  }
  return [...head, ...middle, ...tail];
}

/**
 * A changed word's own part: when one word contains the other at an edge ("draft" and "draft."),
 * only the difference is marked. Null when neither contains the other ("sections", "Sections").
 */
function edgeSplit(word: string, other: string, mark: DiffMark): DiffPart[] | null {
  if (word.startsWith(other)) return [{ text: other, mark: "same" }, { text: word.slice(other.length), mark }];
  if (word.endsWith(other)) return [{ text: word.slice(0, word.length - other.length), mark }, { text: other, mark: "same" }];
  if (other.startsWith(word) || other.endsWith(word)) return [{ text: word, mark: "same" }];
  return null;
}

/** A part and the place it belongs to (-1 for unchanged text), so two places stay apart. */
interface Piece extends DiffPart {
  place: number;
}

/** Joins neighbouring parts of one place, and the spaces between a place's words into it. */
function tidy(pieces: Piece[]): DiffPart[] {
  const out: Piece[] = [];
  for (const piece of pieces) {
    if (piece.text.length === 0) continue;
    const last = out[out.length - 1];
    if (last && last.mark === piece.mark && (piece.mark === "same" || last.place === piece.place)) {
      last.text += piece.text;
      continue;
    }
    const gap = out[out.length - 2];
    if (piece.mark !== "same" && last?.mark === "same" && /^\s+$/.test(last.text) && gap?.mark === piece.mark && gap.place === piece.place) {
      out.pop();
      gap.text += last.text + piece.text;
      continue;
    }
    out.push({ ...piece });
  }
  return out.map(({ text, mark }) => ({ text, mark }));
}

/**
 * Numbers the places and counts them by kind: a run of cuts, of additions, of both (a
 * replacement), or of words that only changed case or punctuation.
 */
function placesOf(ops: Op[]): { place: number[] } & Pick<WordDiff, "cut" | "changed" | "added"> {
  const place = ops.map(() => -1);
  let cut = 0;
  let changed = 0;
  let added = 0;
  let next = 0;
  let k = 0;
  while (k < ops.length) {
    const kind = ops[k]!.kind;
    if (kind === "same") {
      k++;
    } else if (kind === "soft") {
      changed++;
      for (; ops[k]?.kind === "soft"; k++) place[k] = next;
      next++;
    } else {
      let cuts = 0;
      let news = 0;
      for (; ops[k]?.kind === "cut" || ops[k]?.kind === "new"; k++) {
        place[k] = next;
        if (ops[k]!.kind === "cut") cuts++;
        else news++;
      }
      next++;
      if (cuts > 0 && news > 0) changed++;
      else if (cuts > 0) cut++;
      else added++;
    }
  }
  return { place, cut, changed, added };
}

export function wordDiff(beforeText: string, afterText: string): WordDiff {
  const ops = align(tokenize(beforeText), tokenize(afterText));
  const { place, ...counts } = placesOf(ops);
  const before: Piece[] = [];
  const after: Piece[] = [];
  ops.forEach((op, k) => {
    const at = (parts: DiffPart[]) => parts.map((part) => ({ ...part, place: part.mark === "same" ? -1 : place[k]! }));
    if (op.kind === "same") {
      before.push(...at([{ text: op.a.word, mark: "same" }]));
      after.push(...at([{ text: op.b.word, mark: "same" }]));
    } else if (op.kind === "soft") {
      before.push(...at(edgeSplit(op.a.word, op.b.word, "cut") ?? [{ text: op.a.word, mark: "same" }]));
      after.push(...at(edgeSplit(op.b.word, op.a.word, "new") ?? [{ text: op.b.word, mark: "new" }]));
    } else if (op.kind === "cut") {
      before.push(...at([{ text: op.a.word, mark: "cut" }]));
    } else {
      after.push(...at([{ text: op.b.word, mark: "new" }]));
    }
    if ("a" in op) before.push({ text: op.a.space, mark: "same", place: -1 });
    if ("b" in op) after.push({ text: op.b.space, mark: "same", place: -1 });
  });
  return { before: tidy(before), after: tidy(after), ...counts };
}

/** The card's count, e.g. "3 cut, 2 changed". */
export function changeSummary(diff: Pick<WordDiff, "cut" | "changed" | "added">): string {
  const parts: string[] = [];
  if (diff.cut > 0) parts.push(`${diff.cut} cut`);
  if (diff.changed > 0) parts.push(`${diff.changed} changed`);
  if (diff.added > 0) parts.push(`${diff.added} added`);
  return parts.length > 0 ? parts.join(", ") : "Only the spacing changed";
}
