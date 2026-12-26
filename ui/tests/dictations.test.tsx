import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from "vitest";
import { createBridge } from "../src/bridge/bridge";
import { createMockHost } from "../src/bridge/mock";
import type { MockHost } from "../src/bridge/mock";
import { Hub } from "../src/hub/Hub";
import { installDictationsMock } from "../src/hub/mockDictations";
import type { DictationsScenario } from "../src/hub/mockDictations";

// Two macrotasks: the mock answers a command in one, and events it raises arrive in the next.
const settle = async () => {
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
};

async function openDictations(scenario: DictationsScenario = {}, talk = false): Promise<MockHost> {
  const host = createMockHost(
    talk ? { status: { kind: "ready", hotkey: "Ctrl", paused: false, offlineFallback: false, talkKeys: ["Left Ctrl", "Left Win"], provider: "Gemini", usedUp: null } } : {},
  );
  installDictationsMock(host, scenario);
  const bridge = createBridge(host.transport);
  const ready = await bridge.ready();
  render(<Hub bridge={bridge} snapshot={ready} />);
  await settle();
  await settle();
  return host;
}

const calls = (host: MockHost, name: string) => host.calls.filter((c) => c.name === name).map((c) => c.args);
const toast = () => screen.getByRole("status");

beforeEach(() => {
  // A fixed "now" at 09:50, so the fixtures read as they do on the board.
  vi.useFakeTimers({ toFake: ["Date"] });
  vi.setSystemTime(new Date(2026, 8, 29, 9, 50));
});

afterEach(() => {
  vi.useRealTimers();
});

describe("Dictations", () => {
  it("shows the latest as the hero, then the rest in day groups", async () => {
    await openDictations();

    const hero = screen.getByRole("region", { name: "Latest Dictation" });
    expect(hero.textContent).toContain("into Outlook · 2 min ago");
    expect(screen.getByRole("heading", { name: "Today" })).toBeTruthy();
    expect(screen.getByRole("heading", { name: "Yesterday" })).toBeTruthy();
    const today = screen.getByRole("region", { name: "Today" });
    expect(within(today).queryByText(/Hi Maya/)).toBeNull();
    // The time follows the user's locale (this machine's here).
    expect(within(today).getByText(/^09:12( am)? · Notion$/i)).toBeTruthy();
  });

  it("pastes the latest into the app used before the Hub, and says where", async () => {
    const host = await openDictations();

    fireEvent.click(within(screen.getByRole("region", { name: "Latest Dictation" })).getByRole("button", { name: "Paste Again" }));
    await settle();

    expect(calls(host, "dictations.pasteAgain")).toEqual([{ id: null }]);
    expect(toast().textContent).toContain("Pasted into Outlook");
  });

  it("copies a row, and its icon says Copied", async () => {
    const host = await openDictations();
    const today = screen.getByRole("region", { name: "Today" });

    fireEvent.click(within(today).getAllByRole("button", { name: "Copy" })[0]!);
    await settle();

    expect(calls(host, "dictations.copy")).toEqual([{ id: "d-notion" }]);
    expect(within(today).getByRole("button", { name: "Copied" })).toBeTruthy();
  });

  it("deletes a row at once, and Undo brings it back", async () => {
    const host = await openDictations();

    fireEvent.click(within(screen.getByRole("region", { name: "Today" })).getAllByRole("button", { name: "Delete" })[0]!);
    await settle();
    expect(screen.queryByText(/load factor/)).toBeNull();
    expect(toast().textContent).toContain("Dictation deleted");

    fireEvent.click(within(toast()).getByRole("button", { name: "Undo" }));
    await settle();

    expect(calls(host, "dictations.undoDelete")).toEqual([{ id: "d-notion" }]);
    expect(screen.getByText(/load factor/)).toBeTruthy();
  });

  it("searches every kept Dictation, hides the hero while searching, and says when nothing matches", async () => {
    await openDictations();
    const search = screen.getByRole("searchbox", { name: "Search Dictations" });

    fireEvent.change(search, { target: { value: "maya" } });
    expect(screen.queryByRole("region", { name: "Latest Dictation" })).toBeNull();
    expect(screen.getByText(/Hi Maya/)).toBeTruthy();

    fireEvent.change(search, { target: { value: "invoice" } });
    expect(screen.getByRole("heading", { name: "No Dictations match “invoice”" })).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Clear search" }));
    expect(screen.getByRole("region", { name: "Latest Dictation" })).toBeTruthy();
  });

  it("clears all only after the dialog, then shows the first-run state", async () => {
    const host = await openDictations({ failed: 0 });

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    await settle();
    fireEvent.click(screen.getByRole("menuitem", { name: "Clear all Dictations" }));
    await settle();
    const dialog = screen.getByRole("dialog", { name: "Clear all Dictations?" });
    expect(dialog.textContent).toContain(
      "This removes all 7 Dictations from this PC and sets your words, time saved and speed back to zero.",
    );

    fireEvent.click(within(dialog).getByRole("button", { name: "Clear all" }));
    await settle();
    await settle();

    expect(calls(host, "dictations.clearAll")).toHaveLength(1);
    expect(screen.getByRole("heading", { name: "Your Dictations will show up here" })).toBeTruthy();
    expect(screen.queryByText(/words dictated/)).toBeNull();
  });

  it("shows the stats strip under the subtitle, with the start date and speed against typing on hover (4.1 · 24)", async () => {
    await openDictations();

    const strip = screen.getByText(/words dictated/);
    expect(strip.textContent).toBe("12,480 words dictated · 3 h 48 min saved vs typing · 148 words a minute");
    expect(strip.getAttribute("title")).toMatch(/^Counted on this PC since /);
    expect(within(strip).getByText(/words a minute/).getAttribute("title")).toBe("3.7x typing");

    fireEvent.change(screen.getByRole("searchbox", { name: "Search Dictations" }), { target: { value: "maya" } });
    expect(screen.queryByText(/words dictated/)).toBeNull();
  });

  it("shows no stats strip before anything is counted", async () => {
    await openDictations({ noStats: true });

    expect(screen.getByRole("region", { name: "Latest Dictation" })).toBeTruthy();
    expect(screen.queryByText(/words dictated/)).toBeNull();
  });

  it("copies all as text and says how many", async () => {
    await openDictations();

    fireEvent.click(screen.getByRole("button", { name: "More" }));
    await settle();
    fireEvent.click(screen.getByRole("menuitem", { name: "Copy all as text" }));
    await settle();

    expect(toast().textContent).toContain("Copied 7 Dictations as text");
  });
});

describe("Failed Dictations", () => {
  it("shows one notice per kept failure, with Retry offline only when a model is installed", async () => {
    await openDictations({ failed: 2, noOfflineModel: true });

    const notices = screen.getAllByRole("alert");
    expect(notices).toHaveLength(2);
    expect(notices[0]!.textContent).toContain("One Dictation didn't go through: no internet");
    expect(notices[0]!.textContent).toMatch(/Slack · 09:41( am)? · 12 s of audio/i);
    expect(screen.queryByRole("button", { name: "Retry offline" })).toBeNull();
  });

  it("offers Recover text for a cancelled recording (VED-76)", async () => {
    await openDictations({ cancelled: true, noOfflineModel: false });

    const notice = screen.getByRole("alert");
    expect(notice.textContent).toContain("You cancelled a recording");
    expect(screen.getByRole("button", { name: "Recover text" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Recover offline" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Retry" })).toBeNull();
  });

  it("retries, shows Transcribing meanwhile, then says where the result is", async () => {
    vi.useFakeTimers({ toFake: ["Date", "setTimeout"] });
    vi.setSystemTime(new Date(2026, 8, 29, 9, 50));
    const host = createMockHost();
    installDictationsMock(host);
    const bridge = createBridge(host.transport);
    const ready = bridge.ready();
    await act(() => vi.advanceTimersByTimeAsync(1));
    render(<Hub bridge={bridge} snapshot={await ready} />);
    await act(() => vi.advanceTimersByTimeAsync(10));

    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await act(() => vi.advanceTimersByTimeAsync(10));
    expect(screen.getByRole("alert").textContent).toContain("Transcribing");

    await act(() => vi.advanceTimersByTimeAsync(1500));

    expect(screen.queryByRole("alert")).toBeNull();
    expect(toast().textContent).toContain("Transcribed. It's at the top, ready to paste.");
    expect(screen.getByRole("region", { name: "Latest Dictation" }).textContent).toContain("export bug");
  });

  it("dismisses a failure and says the audio is gone", async () => {
    const host = await openDictations();

    fireEvent.click(screen.getByRole("button", { name: "Dismiss and drop the audio" }));
    await settle();

    expect(calls(host, "dictations.dismiss")).toEqual([{ id: "f-slack" }]);
    expect(screen.queryByRole("alert")).toBeNull();
    expect(toast().textContent).toContain("Dismissed. The audio is gone.");
  });
});

describe("Keep Dictations", () => {
  it("None: says Dictations aren't kept, and Change in Settings goes to the row", async () => {
    await openDictations({ keep: "none", failed: 0 });

    expect(screen.getByText("Not kept. Audio is never saved either.")).toBeTruthy();
    expect(screen.queryByRole("searchbox")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Change in Settings" }));
    await settle();

    expect(screen.getByRole("heading", { level: 1 }).textContent).toBe("Settings");
  });

  it("first run with the Trigger Key on: teaches the hold, then hands-free", async () => {
    await openDictations({ dictations: "empty" }, true);

    expect(screen.getByText(/anywhere and speak, then let go/)).toBeTruthy();
    expect(screen.getByText(/anywhere and speak, then let go/).textContent).toContain("Tap the talk keys twice to talk hands-free");
    expect(screen.queryByText(/double-tap/)).toBeNull();
  });

  it("first run: teaches the Hotkey, and a failure still shows above it", async () => {
    await openDictations({ dictations: "empty" });

    expect(screen.getByRole("heading", { name: "Your Dictations will show up here" })).toBeTruthy();
    expect(screen.getByText(/to bring up the bar, click it and speak/)).toBeTruthy();
    expect(screen.getByRole("alert")).toBeTruthy();
  });
});

describe("Dictations, See what changed and Restore original", () => {
  const hero = () => within(screen.getByRole("region", { name: "Latest Dictation" }));

  it("offers the changes on a Dictation Smart cleanup edited, and nowhere else", async () => {
    await openDictations({ original: true });

    // The Latest hero and the one older row, which also keeps its Restore original action.
    expect(screen.getAllByRole("button", { name: "See what changed" })).toHaveLength(2);
    expect(hero().queryByRole("button", { name: "Restore original" })).toBeNull();
    expect(within(screen.getByRole("region", { name: "Today" })).getByRole("button", { name: "Restore original" })).toBeTruthy();
  });

  it("offers nothing when Smart cleanup left everything alone", async () => {
    await openDictations();

    expect(screen.queryByRole("button", { name: "See what changed" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Restore original" })).toBeNull();
  });

  it("opens the changes under the hero, before and after with the cut and new words marked, and closes them again", async () => {
    await openDictations({ rewrite: true });

    expect(screen.getByRole("region", { name: "Latest Dictation" }).textContent).toContain("Latest · Polish · into Outlook · 2 min ago");
    fireEvent.click(hero().getByRole("button", { name: "See what changed" }));
    await settle();

    const card = screen.getByRole("region", { name: "What Polish changed" });
    expect(card.textContent).toContain("3 cut, 2 changed");
    expect([...card.querySelectorAll("del")].map((d) => d.textContent)).toEqual(["and I think", "some", "maybe"]);
    expect([...card.querySelectorAll("ins")].map((d) => d.textContent)).toEqual([".", "Sections"]);
    expect(hero().getByRole("button", { name: "See what changed" }).getAttribute("aria-expanded")).toBe("true");

    fireEvent.click(hero().getByRole("button", { name: "See what changed" }));
    await settle();
    expect(screen.queryByRole("region", { name: "What Polish changed" })).toBeNull();
  });

  it("restores a rewrite's original from the card and says so plainly", async () => {
    const host = await openDictations({ rewrite: true });

    fireEvent.click(hero().getByRole("button", { name: "See what changed" }));
    await settle();
    fireEvent.click(within(screen.getByRole("region", { name: "What Polish changed" })).getByRole("button", { name: "Restore original" }));
    await settle();

    expect(calls(host, "dictations.restoreOriginal")).toEqual([{ id: "d-outlook" }]);
    expect(toast().textContent).toBe("Original restored.");
    expect(screen.queryByRole("region", { name: "What Polish changed" })).toBeNull();
    expect(hero().getByText(/I think sections two and three/)).toBeTruthy();
  });

  it("opens a row's changes from its meta line, titled for Smart cleanup, and restores with today's words", async () => {
    const host = await openDictations({ original: true });
    const today = within(screen.getByRole("region", { name: "Today" }));

    fireEvent.click(today.getByRole("button", { name: "See what changed" }));
    await settle();
    const card = screen.getByRole("region", { name: "What Smart cleanup changed" });
    fireEvent.click(within(card).getByRole("button", { name: "Restore original" }));
    await settle();

    expect(calls(host, "dictations.restoreOriginal")).toEqual([{ id: "d-notion" }]);
    expect(toast().textContent).toContain("Original restored. This is what you said, before Smart cleanup.");
  });

  it("opens the changes when the pill's See what changed lands on the Dictation", async () => {
    const host = await openDictations({ rewrite: true });
    // jsdom has no scrolling; the screen asks for it only where it exists.
    const scrolled = vi.fn();
    Element.prototype.scrollIntoView = scrolled;
    onTestFinished(() => void delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView);

    act(() => host.emit("hub.show", { screen: "dictations", row: "d-outlook" }));
    await settle();
    await settle();

    const card = screen.getByRole("region", { name: "What Polish changed" });
    expect(card.id).toBe("find-d-outlook");
    expect(scrolled).toHaveBeenCalled();
  });
});
