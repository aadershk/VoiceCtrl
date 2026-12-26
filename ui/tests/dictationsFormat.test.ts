import { describe, expect, it } from "vitest";
import type { DictationItem, FailedDictationItem } from "../src/bridge/contracts.g";
import {
  dayGroups,
  failedDetail,
  failedTitle,
  latestContext,
  matches,
  rowMeta,
  statsText,
  subtitleFor,
} from "../src/hub/dictations/format";

// Tuesday 29 September 2026, 10:00 local time.
const NOW = new Date(2026, 8, 29, 10, 0).getTime();
const at = (day: number, hour: number, minute = 0) => new Date(2026, 8, day, hour, minute).getTime();
const item = (id: string, atMs: number, text = id, app: string | null = null): DictationItem => ({
  id,
  text,
  atMs,
  app,
  hasOriginal: false,
  original: null,
  isRewrite: false,
  rewriteName: null,
});
const LOCALE = "en-GB";

describe("dayGroups", () => {
  it("groups newest first into Today, Yesterday, weekdays of this week, then dates", () => {
    const groups = dayGroups(
      [item("a", at(29, 9)), item("b", at(29, 8)), item("c", at(28, 18)), item("d", at(26, 12)), item("e", at(14, 9))],
      NOW,
      LOCALE,
    );

    expect(groups.map((g) => [g.label, g.items.map((i) => i.id)])).toEqual([
      ["Today", ["a", "b"]],
      ["Yesterday", ["c"]],
      ["Saturday", ["d"]],
      ["14 September", ["e"]],
    ]);
  });
});

describe("latestContext", () => {
  it("names the app and how long ago", () => {
    expect(latestContext(item("a", NOW - 2 * 60_000, "x", "Outlook"), NOW, LOCALE)).toBe("into Outlook · 2 min ago");
    expect(latestContext(item("a", NOW - 20_000), NOW, LOCALE)).toBe("just now");
    expect(latestContext(item("a", at(29, 7, 5)), NOW, LOCALE)).toBe("today at 07:05");
    expect(latestContext(item("a", at(28, 18, 5), "x", "Slack"), NOW, LOCALE)).toBe("into Slack · yesterday at 18:05");
  });

  it("leads with the Saved rewrite that made it (4.1 · 19)", () => {
    const polished = { ...item("a", NOW - 20_000, "x", "Outlook"), isRewrite: true, rewriteName: "Polish" };
    expect(latestContext(polished, NOW, LOCALE)).toBe("Polish · into Outlook · just now");
    expect(latestContext({ ...polished, app: null }, NOW, LOCALE)).toBe("Polish · just now");
  });
});

describe("rows", () => {
  it("show the time, then the app when it is known", () => {
    expect(rowMeta(item("a", at(29, 9, 12), "x", "Notion"), LOCALE)).toBe("09:12 · Notion");
    expect(rowMeta(item("a", at(29, 9, 12)), LOCALE)).toBe("09:12");
  });

  it("match a search anywhere in the text, ignoring case and spacing", () => {
    expect(matches(item("a", NOW, "Send the Invoice today"), "  invoice ")).toBe(true);
    expect(matches(item("a", NOW, "Send the Invoice today"), "receipt")).toBe(false);
  });
});

describe("Failed Dictation notices", () => {
  const failed: FailedDictationItem = { id: "f", reason: "noInternet", atMs: at(29, 9, 41), app: "Slack", audioSeconds: 12, retrying: false };

  it("say why, then where, when and how much audio is kept", () => {
    expect(failedTitle(failed)).toBe("One Dictation didn't go through: no internet");
    expect(failedTitle({ ...failed, reason: "timedOut" })).toBe("One Dictation didn't go through: it timed out");
    expect(failedDetail(failed, LOCALE)).toBe("Slack · 09:41 · 12 s of audio, kept until you retry, dismiss it or quit");
    expect(failedDetail({ ...failed, app: null }, LOCALE)).toBe("09:41 · 12 s of audio, kept until you retry, dismiss it or quit");
  });

  it("tell a cancelled recording apart: recoverable, and kept for 10 minutes", () => {
    const cancelled = { ...failed, reason: "cancelled" as const };

    expect(failedTitle(cancelled)).toBe("You cancelled a recording: its text can still be recovered");
    expect(failedDetail(cancelled, LOCALE)).toBe(
      "Slack · 09:41 · 12 s of audio, kept for 10 minutes, until you recover it, dismiss it or quit",
    );
  });
});

describe("subtitleFor", () => {
  it("follows Keep Dictations", () => {
    expect(subtitleFor("last50")).toBe("Your last 50, kept on this PC. Audio is never saved.");
    expect(subtitleFor("last24Hours")).toBe("The last 24 hours, kept on this PC. Audio is never saved.");
    expect(subtitleFor("none")).toBe("Not kept. Audio is never saved either.");
  });
});

describe("stats strip (4.1 · 24)", () => {
  const since = new Date(2026, 9, 21).getTime();

  it("time saved is typing the words at 40 a minute minus the time talking; speed is words per minute talked", () => {
    // 12,480 words in 5,060 s: 312 min to type, 84.3 min talked.
    const text = statsText({ words: 12_480, spokenSeconds: 5_060, sinceMs: since }, "en-GB");
    expect(text).toEqual({ words: "12,480", saved: "3 h 48 min", wpm: "148", timesTyping: "3.7x typing", since: "21 October" });
  });

  it("says minutes under an hour, whole hours from ten, and never a negative saving", () => {
    expect(statsText({ words: 400, spokenSeconds: 180, sinceMs: since }, "en-GB").saved).toBe("7 min");
    expect(statsText({ words: 40_000, spokenSeconds: 18_000, sinceMs: since }, "en-GB").saved).toBe("12 h");
    expect(statsText({ words: 2_400, spokenSeconds: 1_200, sinceMs: since }, "en-GB").saved).toBe("40 min");
    expect(statsText({ words: 4_800, spokenSeconds: 2_400, sinceMs: since }, "en-GB").saved).toBe("1 h 20 min");
    const slow = statsText({ words: 10, spokenSeconds: 60, sinceMs: since }, "en-GB");
    expect(slow.saved).toBe("under 1 min");
    expect(slow.timesTyping).toBeNull();
  });
});
