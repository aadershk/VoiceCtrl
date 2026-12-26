import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { createBridge } from "../src/bridge/bridge";
import { createMockHost } from "../src/bridge/mock";
import type { MockHost } from "../src/bridge/mock";
import { Hub } from "../src/hub/Hub";
import { installSettingsMock } from "../src/hub/mockSettings";
import type { SettingsScenario } from "../src/hub/mockSettings";
import { wordCount } from "../src/hub/settings/SavedRewrites";

// Saved rewrites in Settings → Dictation (4.1 · 19, mockup parts 1 and 2).

const settle = async () => {
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
};

async function openSettings(scenario: SettingsScenario = {}): Promise<MockHost> {
  const host = createMockHost();
  installSettingsMock(host, scenario);
  const bridge = createBridge(host.transport);
  const ready = await bridge.ready();
  render(<Hub bridge={bridge} snapshot={ready} />);
  fireEvent.click(within(screen.getByRole("navigation", { name: "Hub" })).getByRole("button", { name: "Settings" }));
  await settle();
  await settle();
  return host;
}

async function press(...codes: { code: string; key: string }[]) {
  for (const k of codes) fireEvent.keyDown(window, k);
  for (const k of [...codes].reverse()) fireEvent.keyUp(window, k);
  await settle();
}

const Ctrl = { code: "ControlLeft", key: "Control" };
const Alt = { code: "AltLeft", key: "Alt" };
const Win = { code: "MetaLeft", key: "Meta" };
const K = { code: "KeyK", key: "k" };
const A = { code: "KeyA", key: "a" };

const calls = (host: MockHost, name: string) => host.calls.filter((c) => c.name === name).map((c) => c.args);
const list = () => within(screen.getByRole("group", { name: "Saved rewrites" }));
const editor = () => within(screen.getByRole("button", { name: "Save rewrite" }).closest("form") as HTMLElement);
const toastSaying = (text: string) => screen.getAllByRole("status").find((el) => el.textContent?.includes(text));
const type = (label: string, value: string) => fireEvent.change(editor().getByLabelText(label), { target: { value } });
const names = () => list().queryAllByText((_, el) => el?.tagName === "B").map((b) => b.textContent);

describe("Saved rewrites", () => {
  it("lists each rewrite under the Rewrite key on one line, its name and key or No key", async () => {
    await openSettings({ savedRewrites: "mockup" });

    expect(names()).toEqual(["Polish", "AI prompt", "Client email", "Dutch"]);
    // The instruction opens with Edit (4.1 · 44).
    expect(list().queryByText(/^Translate it into Dutch/)).toBeNull();
    expect(list().getByText("No key")).toBeTruthy();
    expect(list().getByRole("button", { name: "Edit “Polish”" })).toBeTruthy();
    const order = [...document.querySelectorAll(".vc-setting > .vc-setting-label > b")].map((b) => b.textContent);
    expect(order.indexOf("Saved rewrites")).toBe(order.indexOf("Rewrite keys") + 1);
    expect(order.indexOf("Paste Again")).toBe(order.indexOf("Dutch") + 1);
  });

  it("adds one: counts the words, offers it by name, and saves it at the end", async () => {
    const host = await openSettings();

    fireEvent.click(screen.getByRole("button", { name: "Add a rewrite" }));
    await settle();
    type("Name", "Shorter");
    type("Rewrite it to", "Make it half as long. Keep every date.");
    expect(editor().getByText("8 of 60 words")).toBeTruthy();
    expect(editor().getByText("Or hold the Rewrite keys and say “Shorter”.")).toBeTruthy();
    expect(editor().getByText("No key")).toBeTruthy();
    expect(editor().queryByRole("button", { name: "Remove rewrite" })).toBeNull();

    fireEvent.click(editor().getByRole("button", { name: "Save rewrite" }));
    await settle();

    expect(calls(host, "settings.saveSavedRewrite")).toEqual([
      { index: null, name: "Shorter", instruction: "Make it half as long. Keep every date.", key: null },
    ]);
    expect(names()).toEqual(["Polish", "AI prompt", "Shorter"]);
    expect(toastSaying("Saved “Shorter”")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Save rewrite" })).toBeNull();
  });

  it("says what is wrong under the field and keeps the editor open", async () => {
    await openSettings();

    fireEvent.click(screen.getByRole("button", { name: "Add a rewrite" }));
    await settle();
    type("Rewrite it to", "Shorter.");
    fireEvent.click(editor().getByRole("button", { name: "Save rewrite" }));
    await settle();
    expect(editor().getByRole("alert").textContent).toBe("Give it a name.");
    expect(editor().getByLabelText("Name").getAttribute("aria-invalid")).toBe("true");

    type("Name", "polish");
    fireEvent.click(editor().getByRole("button", { name: "Save rewrite" }));
    await settle();
    expect(editor().getByRole("alert").textContent).toBe("There's already a rewrite called “polish”.");

    type("Name", "Shorter");
    type("Rewrite it to", Array.from({ length: 61 }, () => "word").join(" "));
    expect(editor().getByText("61 of 60 words")).toBeTruthy();
    fireEvent.click(editor().getByRole("button", { name: "Save rewrite" }));
    await settle();
    expect(editor().getByRole("alert").textContent).toBe("Use up to 60 words.");
  });

  it("edits one in place, and chooses a new key that comes back to the editor until Save", async () => {
    const host = await openSettings();

    fireEvent.click(list().getByRole("button", { name: "Edit “Polish”" }));
    await settle();
    expect((editor().getByLabelText("Name") as HTMLInputElement).value).toBe("Polish");
    expect(editor().getByText("Or hold the Rewrite keys and say “Polish”.")).toBeTruthy();

    fireEvent.click(editor().getByRole("button", { name: "Change key" }));
    await settle();
    expect(calls(host, "settings.captureSavedRewriteKey")).toEqual([{ index: 0 }]);
    await press(Win, Alt, A);
    expect(screen.getByText("That's the key for “AI prompt”. Choose another key.")).toBeTruthy();
    await press(Ctrl, Alt, K);

    expect(editor().getByRole("button", { name: "Change key" })).toBeTruthy();
    expect(editor().getByText("K")).toBeTruthy();
    expect(calls(host, "settings.saveSavedRewrite")).toEqual([]);

    fireEvent.click(editor().getByRole("button", { name: "Save rewrite" }));
    await settle();
    expect(calls(host, "settings.saveSavedRewrite")[0]).toMatchObject({ index: 0, key: { modifiers: ["Ctrl", "Alt"], keyLabel: "K" } });
    expect(list().getByText("K")).toBeTruthy();
  });

  it("drops a key with Remove, so it runs only by name", async () => {
    const host = await openSettings();

    fireEvent.click(list().getByRole("button", { name: "Edit “AI prompt”" }));
    await settle();
    fireEvent.click(editor().getByRole("button", { name: "Remove key" }));
    fireEvent.click(editor().getByRole("button", { name: "Save rewrite" }));
    await settle();

    expect(calls(host, "settings.saveSavedRewrite")[0]).toMatchObject({ index: 1, key: null });
    expect(list().getByText("No key")).toBeTruthy();
  });

  it("removes one at once, and Undo puts it back in its place", async () => {
    const host = await openSettings();

    fireEvent.click(list().getByRole("button", { name: "Edit “Polish”" }));
    await settle();
    fireEvent.click(editor().getByRole("button", { name: "Remove rewrite" }));
    await settle();
    expect(names()).toEqual(["AI prompt"]);

    const toast = toastSaying("Removed “Polish”")!;
    fireEvent.click(within(toast).getByRole("button", { name: "Undo" }));
    await settle();

    expect(calls(host, "settings.restoreSavedRewrite")[0]).toMatchObject({ index: 0, name: "Polish" });
    expect(names()).toEqual(["Polish", "AI prompt"]);
  });

  it("can't add an eleventh, and says why", async () => {
    await openSettings({ savedRewrites: "full" });

    expect((screen.getByRole("button", { name: "Add a rewrite" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByText("10 is the most there can be. Remove one to add another.")).toBeTruthy();
  });

  it("says when another app holds a rewrite's key", async () => {
    await openSettings({ savedRewrites: "taken" });

    expect(list().getByText("Another app is using Win + Alt + P, so this key can't work. Choose other keys.")).toBeTruthy();
  });

  it("offers the by-name hint only while there is a Rewrite key", async () => {
    await openSettings({ rewriteKey: null });

    fireEvent.click(list().getByRole("button", { name: "Edit “Polish”" }));
    await settle();

    expect(editor().queryByText(/Or hold the Rewrite key/)).toBeNull();
  });

  it("puts the keyboard back on Edit when Esc closes the editor that replaced its row", async () => {
    await openSettings();
    const edit = list().getByRole("button", { name: "Edit “Polish”" });

    edit.focus();
    fireEvent.click(edit);
    await settle();
    fireEvent.keyDown(editor().getByLabelText("Name"), { key: "Escape" });
    await settle();

    expect(document.activeElement).toBe(list().getByRole("button", { name: "Edit “Polish”" }));
  });

  it("counts words as Core does", () => {
    expect(wordCount("")).toBe(0);
    expect(wordCount("  one\ttwo\nthree  ")).toBe(3);
  });
});
