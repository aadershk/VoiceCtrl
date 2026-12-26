/**
 * The Dictations screen's fake host commands (spec §6), for `npm run dev`, Vitest and the
 * Playwright visual tests. The sample Dictations are the approved board's (research 10), placed
 * relative to the page's clock, so a fixed clock of 09:50 gives the board's times exactly.
 */
import type { MockHost } from "../bridge/mock";
import type { DictationItem, DictationsView, FailedDictationItem, KeepDictations } from "../bridge/contracts.g";

const MIN = 60_000;

export interface DictationsScenario {
  /** "empty": nothing kept yet (first run). */
  dictations?: "some" | "empty";
  keep?: KeepDictations;
  /** How many Failed Dictations are kept; the board shows one. */
  failed?: number;
  /** The first kept entry is a cancelled recording (VED-76), not a failure. */
  cancelled?: boolean;
  /** The first Failed Dictation is being retried. */
  retrying?: boolean;
  /** No offline model, so no "Retry offline". */
  noOfflineModel?: boolean;
  /** Retries fail again. */
  retryFails?: boolean;
  /** Smart cleanup edited the newest two, so they offer "See what changed" and "Restore original". */
  original?: boolean;
  /** The newest is a Saved rewrite, "Polish" (4.1 · 19). */
  rewrite?: boolean;
  /** Nothing counted yet (an update from 4.0 with Dictations kept), so no stats strip. */
  noStats?: boolean;
  /** How the host answers Paste Again. */
  paste?: "pasted" | "copied" | "failed" | "noWindow" | "busy";
}

/** Reads a scenario from the page URL, e.g. `hub.html?dictations=empty&failed=2&keep=none`. */
export function dictationsScenarioFromQuery(search: string): DictationsScenario {
  const q = new URLSearchParams(search);
  const scenario: DictationsScenario = {};
  if (q.get("dictations") === "empty") scenario.dictations = "empty";
  const keep = q.get("keep");
  if (keep === "last50" || keep === "last24Hours" || keep === "none") scenario.keep = keep;
  const failed = q.get("failed");
  if (failed) scenario.failed = Number(failed);
  if (q.get("retrying") === "1") scenario.retrying = true;
  if (q.get("cancelled") === "1") scenario.cancelled = true;
  if (q.get("offlineModel") === "0") scenario.noOfflineModel = true;
  if (q.get("retryFails") === "1") scenario.retryFails = true;
  if (q.get("original") === "1") scenario.original = true;
  if (q.get("rewrite") === "1") scenario.rewrite = true;
  if (q.get("stats") === "0") scenario.noStats = true;
  const paste = q.get("paste");
  if (paste === "pasted" || paste === "copied" || paste === "failed" || paste === "noWindow" || paste === "busy") scenario.paste = paste;
  return scenario;
}

/** A Dictation as Smart cleanup left it alone. */
function plain(id: string, text: string, atMs: number, app: string | null): DictationItem {
  return { id, text, atMs, app, hasOriginal: false, original: null, isRewrite: false, rewriteName: null };
}

/** The board's Dictations, newest first, around `now`. */
export function sampleDictations(now: number): DictationItem[] {
  const day = new Date(now);
  const yesterdayAt = (h: number, m: number) => new Date(day.getFullYear(), day.getMonth(), day.getDate() - 1, h, m).getTime();
  return [
    plain(
      "d-outlook",
      "Hi Maya, thanks for sending the draft over. I've gone through sections two and three and left comments on the forecasting part. Can we find thirty minutes on Thursday?",
      now - 2 * MIN,
      "Outlook",
    ),
    plain("d-notion", "Next step is to compare the load factor on the Amsterdam to Lisbon route before and after the schedule change.", now - 38 * MIN, "Notion"),
    plain("d-chrome", "Best noise cancelling headphones under two hundred euros", now - 63 * MIN, "Chrome"),
    plain("d-teams", "Can you move our one-to-one to Friday morning? Thursday is packed.", now - 80 * MIN, "Teams"),
    plain("d-whatsapp", "Running ten minutes late, save me a seat.", yesterdayAt(18, 5), "WhatsApp"),
    plain("d-vscode", "Add a docstring explaining why we clip the forecast at zero.", yesterdayAt(16, 30), "VS Code"),
    plain("d-word", "The results suggest that the effect is strongest on routes with a single competitor.", yesterdayAt(11, 2), "Word"),
  ];
}

/** What was said before Smart cleanup, for the newest two (`original=1`). */
const ORIGINALS: Record<string, string> = {
  "d-outlook":
    "Hi Maya, um, thanks for sending the draft over. I've gone through, like, sections two and three and I left some comments on the forecasting part. Can we maybe find thirty minutes on Thursday?",
  "d-notion": "So the next step is to compare the load factor on the Amsterdam to Lisbon route, before and after the the schedule change.",
};

/** The mockup's Saved rewrite (`rewrite=1`): Polish made the newest from this. */
const POLISHED = {
  before:
    "Hi Maya, I went through the draft and I think sections two and three are fine, but the forecasting part needs some more work. Can we maybe find thirty minutes on Thursday to go through it?",
  after:
    "Hi Maya, I went through the draft. Sections two and three are fine, but the forecasting part needs more work. Can we find thirty minutes on Thursday to go through it?",
};

function withChanges(items: DictationItem[], scenario: DictationsScenario): DictationItem[] {
  return items.map((d, i) => {
    if (scenario.rewrite && i === 0) {
      return { ...d, text: POLISHED.after, hasOriginal: true, original: POLISHED.before, isRewrite: true, rewriteName: "Polish" };
    }
    const original = scenario.original ? ORIGINALS[d.id] : undefined;
    return original ? { ...d, hasOriginal: true, original } : d;
  });
}

function sampleFailed(now: number, count: number, retrying: boolean, cancelled: boolean): FailedDictationItem[] {
  const all: FailedDictationItem[] = [
    { id: "f-slack", reason: cancelled ? "cancelled" : "noInternet", atMs: now - 9 * MIN, app: "Slack", audioSeconds: 12, retrying },
    { id: "f-mail", reason: "timedOut", atMs: now - 21 * MIN, app: "Mail", audioSeconds: 34, retrying: false },
  ];
  return all.slice(0, count);
}

const RECOVERED = "Pushed the fix for the export bug, can someone give it a quick look before the release?";

export function installDictationsMock(host: MockHost, scenario: DictationsScenario = {}): void {
  const now = Date.now();
  let view: DictationsView = {
    keep: scenario.keep ?? "last50",
    dictations:
      scenario.dictations === "empty" || scenario.keep === "none"
        ? []
        : withChanges(sampleDictations(now), scenario),
    failed: sampleFailed(now, scenario.failed ?? 1, scenario.retrying ?? false, scenario.cancelled ?? false),
    canRetryOffline: !scenario.noOfflineModel,
    pasteAgainKeys: ["Ctrl", "Shift", "V"],
    // 12,480 words at 148 a minute, counted for six weeks (4.1 · 24).
    stats:
      scenario.keep === "none" || scenario.dictations === "empty" || scenario.noStats
        ? null
        : { words: 12_480, spokenSeconds: 5_060, sinceMs: now - 42 * 24 * 60 * MIN },
  };
  const deleted = new Map<string, DictationItem>();
  const update = (patch: Partial<DictationsView>) => {
    view = { ...view, ...patch };
    host.emit("dictations.changed", { dictations: view });
  };

  host.handle("dictations.get", () => view);
  // As the host does: the original becomes the text, and what made the change is forgotten.
  host.handle("dictations.restoreOriginal", ({ id }) => {
    update({
      dictations: view.dictations.map((d) =>
        d.id === id && d.original !== null
          ? { ...d, text: d.original, hasOriginal: false, original: null, isRewrite: false, rewriteName: null }
          : d,
      ),
    });
    return null;
  });

  host.handle("dictations.pasteAgain", ({ id }) => {
    const item = id === null ? view.dictations[0] : view.dictations.find((d) => d.id === id);
    const outcome = scenario.paste ?? "pasted";
    return { outcome, app: outcome === "noWindow" || outcome === "busy" ? null : (item?.app ?? null) };
  });

  host.handle("dictations.copy", () => null);
  host.handle("dictations.copyAll", () => ({ count: view.dictations.length }));

  host.handle("dictations.delete", ({ id }) => {
    const item = view.dictations.find((d) => d.id === id);
    if (item) {
      deleted.set(id, item);
      update({ dictations: view.dictations.filter((d) => d.id !== id) });
    }
    return null;
  });

  host.handle("dictations.undoDelete", ({ id }) => {
    const item = deleted.get(id);
    if (item) {
      deleted.delete(id);
      update({ dictations: [...view.dictations, item].sort((a, b) => b.atMs - a.atMs) });
    }
    return null;
  });

  host.handle("dictations.clearAll", () => {
    deleted.clear();
    update({ dictations: [], stats: null });
    return null;
  });

  host.handle("dictations.dismiss", ({ id }) => {
    update({ failed: view.failed.filter((f) => f.id !== id) });
    return null;
  });

  host.handle("dictations.retry", ({ id }) => {
    const failed = view.failed.find((f) => f.id === id);
    if (!failed || failed.retrying) return { outcome: "ignored" as const };
    update({ failed: view.failed.map((f) => (f.id === id ? { ...f, retrying: true } : f)) });
    return new Promise((resolve) => {
      setTimeout(() => {
        if (scenario.retryFails) {
          update({ failed: view.failed.map((f) => (f.id === id ? { ...f, retrying: false } : f)) });
          resolve({ outcome: "failed" });
          return;
        }
        const recovered = plain(`d-${id}`, RECOVERED, Date.now(), failed.app);
        update({
          failed: view.failed.filter((f) => f.id !== id),
          dictations: view.keep === "none" ? view.dictations : [recovered, ...view.dictations],
        });
        resolve({ outcome: "transcribed" });
      }, 1400);
    });
  });
}
