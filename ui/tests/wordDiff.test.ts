import { describe, expect, it } from "vitest";
import { changeSummary, wordDiff } from "../src/hub/dictations/wordDiff";
import type { DiffPart } from "../src/hub/dictations/wordDiff";

/** Cut words as [-…-], new words as {+…+}. */
const show = (parts: DiffPart[]) =>
  parts.map((p) => (p.mark === "cut" ? `[-${p.text}-]` : p.mark === "new" ? `{+${p.text}+}` : p.text)).join("");

describe("wordDiff (4.1 · 19)", () => {
  it("marks the words cut, and only the punctuation or case a kept word changed, as the mockup shows", () => {
    const diff = wordDiff(
      "Hi Maya, I went through the draft and I think sections two and three are fine, but the forecasting part needs some more work. Can we maybe find thirty minutes on Thursday to go through it?",
      "Hi Maya, I went through the draft. Sections two and three are fine, but the forecasting part needs more work. Can we find thirty minutes on Thursday to go through it?",
    );

    expect(show(diff.before)).toBe(
      "Hi Maya, I went through the draft [-and I think-] sections two and three are fine, but the forecasting part needs [-some-] more work. Can we [-maybe-] find thirty minutes on Thursday to go through it?",
    );
    expect(show(diff.after)).toBe(
      "Hi Maya, I went through the draft{+.+} {+Sections+} two and three are fine, but the forecasting part needs more work. Can we find thirty minutes on Thursday to go through it?",
    );
    expect(changeSummary(diff)).toBe("3 cut, 2 changed");
  });

  it("counts a replaced run as one change and new words as added", () => {
    const diff = wordDiff("send it to John tomorrow", "send it to Sarah tomorrow please");

    expect(show(diff.before)).toBe("send it to [-John-] tomorrow");
    expect(show(diff.after)).toBe("send it to {+Sarah+} tomorrow {+please+}");
    expect(changeSummary(diff)).toBe("1 changed, 1 added");
  });

  it("marks a dropped comma as cut and keeps the word", () => {
    const diff = wordDiff("well, fine", "well fine");

    expect(show(diff.before)).toBe("well[-,-] fine");
    expect(show(diff.after)).toBe("well fine");
    expect(changeSummary(diff)).toBe("1 changed");
  });

  it("keeps line breaks, so a list reads as a list", () => {
    const diff = wordDiff("milk eggs bread", "Milk\neggs\nbread");

    expect(diff.after.map((p) => p.text).join("")).toBe("Milk\neggs\nbread");
    expect(show(diff.after)).toBe("{+Milk+}\neggs\nbread");
  });

  it("says when nothing but the spacing changed", () => {
    const diff = wordDiff("one  two", "one two");

    expect(diff.cut + diff.changed + diff.added).toBe(0);
    expect(changeSummary(diff)).toBe("Only the spacing changed");
  });

  it("handles an empty side", () => {
    expect(show(wordDiff("", "all new").after)).toBe("{+all new+}");
    expect(show(wordDiff("all gone", "").before)).toBe("[-all gone-]");
    expect(changeSummary(wordDiff("all gone", ""))).toBe("1 cut");
  });

  it("shows a very long rewrite as one change rather than searching it word by word", () => {
    const before = Array.from({ length: 1200 }, (_, i) => `a${i}`).join(" ");
    const after = Array.from({ length: 1200 }, (_, i) => `b${i}`).join(" ");

    const diff = wordDiff(`start ${before} end`, `start ${after} end`);

    expect(changeSummary(diff)).toBe("1 changed");
    expect(diff.before[0]).toEqual({ text: "start ", mark: "same" });
  });
});
