import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { createBridge } from "../src/bridge/bridge";
import { createMockHost } from "../src/bridge/mock";
import type { MockHost } from "../src/bridge/mock";
import { Hub } from "../src/hub/Hub";
import { installSettingsMock } from "../src/hub/mockSettings";
import { installTranscriptionMock } from "../src/hub/mockTranscription";
import type { TranscriptionScenario } from "../src/hub/mockTranscription";
import { rowDomId } from "../src/hub/screens";

// Two macrotasks: the mock answers a command in one, and events it raises arrive in the next.
const settle = async () => {
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
  await act(() => new Promise((resolve) => setTimeout(resolve, 0)));
};

const wait = (ms: number) => act(() => new Promise((resolve) => setTimeout(resolve, ms)));

async function openSettings(scenario: TranscriptionScenario = {}): Promise<MockHost> {
  const host = createMockHost();
  installSettingsMock(host);
  installTranscriptionMock(host, scenario);
  const bridge = createBridge(host.transport);
  const ready = await bridge.ready();
  render(<Hub bridge={bridge} snapshot={ready} />);
  fireEvent.click(within(screen.getByRole("navigation", { name: "Hub" })).getByRole("button", { name: "Settings" }));
  await settle();
  await settle();
  return host;
}

const row = (id: string) => {
  const el = document.getElementById(rowDomId(id));
  if (!el) throw new Error(`No row ${id}`);
  return within(el);
};

const GOOD_KEY = "AIzaSyD-1234567890abcdefghijklmnop9z8y";

/** Opens How polished's menu: one item per level. */
async function levelMenu(current = "Clean"): Promise<HTMLElement[]> {
  fireEvent.click(row("default-cleanup").getByRole("button", { name: `How polished: ${current}` }));
  await settle();
  return row("default-cleanup").getAllByRole("menuitem");
}

const levelName = (item: HTMLElement) => item.querySelector("b")?.textContent;

async function pickLevel(label: string, current = "Clean") {
  const item = (await levelMenu(current)).find((i) => levelName(i) === label);
  if (!item) throw new Error(`No level ${label}`);
  fireEvent.click(item);
  await settle();
}

const levelCalls = (host: MockHost) => host.calls.filter((c) => c.name === "settings.setDefaultCleanup").map((c) => c.args);

async function type(label: string | RegExp, value: string) {
  fireEvent.change(screen.getByLabelText(label), { target: { value } });
  await settle();
}

describe("Settings, Mode", () => {
  it("shows the saved Mode and saves another through the host", async () => {
    const host = await openSettings();

    expect(row("mode").getByRole("radio", { name: "Auto" }).getAttribute("aria-checked")).toBe("true");
    fireEvent.click(row("mode").getByRole("radio", { name: "Offline" }));
    await settle();

    expect(host.calls.find((c) => c.name === "settings.setMode")?.args).toEqual({ mode: "offline" });
    expect(row("mode").getByRole("radio", { name: "Offline" }).getAttribute("aria-checked")).toBe("true");
  });

  it("says Online needs a key while none is saved, and only then", async () => {
    await openSettings({ mode: "online", key: "none" });
    expect(row("mode").getByRole("status").textContent).toBe("Online needs a Gemini API key. Add one below.");
  });

  it("has nothing to say about Online once a key is saved", async () => {
    await openSettings({ mode: "online", key: "works" });
    expect(row("mode").queryByRole("status")).toBeNull();
  });
});

describe("Settings, How polished", () => {
  it("lists the four levels with what each does and its wait on this PC, Clean chosen", async () => {
    await openSettings({ smart: { installed: true } });

    const items = await levelMenu();
    expect(items.map(levelName)).toEqual(["As said", "Light", "Clean", "Polished"]);
    expect(items[2]?.getAttribute("aria-current")).toBe("true");
    expect(items[0]?.textContent).toContain("Every word, “um”s and all · about 1 s");
    expect(items[1]?.textContent).toContain("Takes out the “um”s · about 1 s, or about 4 s when it tidies");
    expect(items[3]?.textContent).toContain("Also tightens wordy sentences · about 4 s every time");
  });

  it("saves the stored name of the level, not its label", async () => {
    const host = await openSettings({ smart: { installed: true } });

    await pickLevel("As said");
    await pickLevel("Polished", "As said");

    expect(levelCalls(host)).toEqual([
      { level: "verbatim", download: false },
      { level: "aggressive", download: false },
    ]);
    expect(row("default-cleanup").getByRole("button", { name: "How polished: Polished" })).toBeTruthy();
  });

  it("shows a level nobody wrote as Clean", async () => {
    await openSettings({ cleanup: "hand-edited" });
    expect(row("default-cleanup").getByRole("button", { name: "How polished: Clean" })).toBeTruthy();
  });

  it("asks for the download before a level that tidies with no model here, and Cancel changes nothing", async () => {
    const host = await openSettings();

    await pickLevel("Polished");
    const dialog = screen.getByRole("dialog", { name: "Download the cleanup model?" });
    expect(dialog.textContent).toContain("It's a one-time download of 2.9 GB");
    fireEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
    await settle();

    expect(levelCalls(host)).toEqual([]);
    expect(row("default-cleanup").getByRole("button", { name: "How polished: Clean" })).toBeTruthy();
  });

  it("downloads once agreed, shows its progress with Cancel, then says it tidies here", async () => {
    const host = await openSettings({ stepMs: 30 });

    await pickLevel("Polished");
    fireEvent.click(within(screen.getByRole("dialog", { name: "Download the cleanup model?" })).getByRole("button", { name: "Download · 2.9 GB" }));
    await settle();
    await settle();

    expect(levelCalls(host)).toEqual([{ level: "aggressive", download: true }]);
    expect(row("default-cleanup").getByText(/^Downloading the cleanup model · /)).toBeTruthy();
    expect(row("default-cleanup").getByRole("button", { name: "Cancel" })).toBeTruthy();

    await wait(600);
    await settle();
    expect(screen.getByText("The cleanup model is ready. Offline now tidies your words.")).toBeTruthy();
    expect(row("default-cleanup").getByText("Tidied by the cleanup model on this PC.")).toBeTruthy();
  });

  it("leaves the waits and the download out in Online, which does the tidying", async () => {
    const host = await openSettings({ mode: "online", key: "works" });

    expect(row("default-cleanup").getByText("Online does the tidying, so every level takes about the same time.")).toBeTruthy();
    const items = await levelMenu();
    expect(items[3]?.textContent).not.toContain("about");
    fireEvent.click(items[3] as HTMLElement);
    await settle();

    expect(screen.queryByRole("dialog")).toBeNull();
    expect(levelCalls(host)).toEqual([{ level: "aggressive", download: false }]);
  });
});

describe("Settings, How polished's line", () => {
  it("says the model isn't downloaded, and Download fetches it", async () => {
    const host = await openSettings();

    expect(row("default-cleanup").getByText("The cleanup model isn't downloaded, so Offline keeps your words as you said them.")).toBeTruthy();
    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Download · 2.9 GB" }));
    await settle();

    expect(host.calls.find((c) => c.name === "settings.setSmartCleanup")?.args).toEqual({ on: true });
  });

  it("keeps cleanup off from a settings file that turned it off, and offers Turn on", async () => {
    const host = await openSettings({ smart: { on: false, installed: true } });

    expect(row("default-cleanup").getByText("Cleanup is off, so Offline keeps your words as you said them.")).toBeTruthy();
    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Turn on" }));
    await settle();

    expect(host.calls.find((c) => c.name === "settings.setSmartCleanup")?.args).toEqual({ on: true });
  });

  it("says for good when long Dictations get the lighter cleanup on this PC", async () => {
    await openSettings({ smart: { installed: true, lighterLong: true } });

    expect(row("default-cleanup").getByText(/The end of a long Dictation can get a lighter cleanup on this PC, so it still pastes in seconds\./)).toBeTruthy();
  });

  it("names no model and offers no choice (4.1 · 79)", async () => {
    await openSettings({ smart: { installed: true } });

    expect(row("default-cleanup").getByText("Tidied by the cleanup model on this PC.")).toBeTruthy();
    expect(row("default-cleanup").queryByText(/Better|Standard/)).toBeNull();
  });

  it("while Better still cleans, shows Standard's download and no ready toast on Cancel (4.1 · 79)", async () => {
    const host = await openSettings({ smart: { installed: true, retired: true, download: { fraction: 0.4 } }, stepMs: 1000 });

    expect(row("default-cleanup").getByText(/^Downloading the cleanup model · /)).toBeTruthy();
    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Cancel" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.cancelSmartCleanup")).toBe(true);
    expect(screen.queryByText("The cleanup model is ready. Offline now tidies your words.")).toBeNull();
  });

  it("Cancel stops the download", async () => {
    const host = await openSettings({ smart: { installed: false, download: { fraction: 0.4 } }, stepMs: 1000 });

    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Cancel" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.cancelSmartCleanup")).toBe(true);
  });

  it("says a stopped download stopped, and Try again resumes it", async () => {
    const host = await openSettings({ smart: { installed: false, download: { fraction: 0.3, failed: true } }, stepMs: 1000 });

    expect(row("default-cleanup").getByText("The cleanup model's download stopped. Check your internet connection.")).toBeTruthy();
    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Try again" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.retrySmartCleanup")).toBe(true);
  });

  it("at As said offers to remove the model, asking first", async () => {
    const host = await openSettings({ cleanup: "verbatim", smart: { installed: true } });

    expect(row("default-cleanup").getByText("Every word stays as you said it, so no cleanup model runs.")).toBeTruthy();
    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Remove the model · frees 2.9 GB" }));
    await settle();
    expect(host.calls.some((c) => c.name === "settings.removeSmartCleanup")).toBe(false);
    fireEvent.click(within(screen.getByRole("dialog", { name: "Remove the cleanup model?" })).getByRole("button", { name: "Remove" }));
    await settle();
    await settle();

    expect(host.calls.some((c) => c.name === "settings.removeSmartCleanup")).toBe(true);
    expect(screen.getByText("Cleanup model removed")).toBeTruthy();
    expect(row("default-cleanup").queryByRole("button", { name: /^Remove the model/ })).toBeNull();
  });
});

describe("Settings, Online rows in Offline mode", () => {
  it("hides the provider and key rows in Offline, and shows them again in Auto", async () => {
    await openSettings({ mode: "offline" });

    expect(screen.queryByText("Online provider")).toBeNull();
    expect(screen.queryByText("Gemini API key")).toBeNull();
    // Quick Find can still land on them: on the Mode row, which says what turns them on.
    expect(document.getElementById(rowDomId("api-key"))?.className).toBe("hub-row-anchor");

    const quickFind = screen.getByRole("combobox", { name: "Quick Find" });
    fireEvent.focus(quickFind);
    fireEvent.change(quickFind, { target: { value: "api key" } });
    fireEvent.keyDown(quickFind, { key: "Enter" });
    await settle();
    expect(document.getElementById(rowDomId("mode"))?.classList.contains("vc-setting-flash")).toBe(true);

    fireEvent.click(row("mode").getByRole("radio", { name: "Auto" }));
    await settle();
    expect(row("online-provider").getByRole("radio", { name: "Gemini" })).toBeTruthy();
    expect(row("api-key").getByText("Gemini API key")).toBeTruthy();
  });
});

describe("Settings, Gemini API key", () => {
  it("shows a working key masked, with Works", async () => {
    await openSettings({ key: "works" });

    expect(row("api-key").getByText("AIza ···· 3f9a")).toBeTruthy();
    expect(row("api-key").getByText("Works")).toBeTruthy();
    expect(row("api-key").getByRole("button", { name: "Change Gemini API key" })).toBeTruthy();
  });

  it("does not claim a key works before anything has checked it", async () => {
    await openSettings({ key: "saved" });

    expect(row("api-key").queryByText("Works")).toBeNull();
    expect(row("api-key").getByText("Saved")).toBeTruthy();
  });

  it("offers Add key when there is none", async () => {
    await openSettings({ key: "none" });

    expect(row("api-key").getByText("Not set")).toBeTruthy();
    expect(row("api-key").getByRole("button", { name: "Add Gemini API key" })).toBeTruthy();
  });

  it("says when Gemini refused the key, and offers to try another", async () => {
    await openSettings({ key: "rejected" });

    expect(row("api-key").getByRole("status").textContent).toBe("That key didn't work · Try another");
    expect(row("api-key").getByRole("button", { name: "Try another Gemini API key" })).toBeTruthy();
  });

  it("saves a key that works after 'Checking the key', and toasts", async () => {
    const host = await openSettings({ key: "none" });

    fireEvent.click(row("api-key").getByRole("button", { name: "Add Gemini API key" }));
    await settle();
    const field = screen.getByLabelText("Gemini API key") as HTMLInputElement;
    expect(field.type).toBe("password");
    expect(field).toBe(document.activeElement);
    await type("Gemini API key", GOOD_KEY);
    fireEvent.click(row("api-key").getByRole("button", { name: "Save" }));
    await settle();

    expect(row("api-key").getByText("Checking the key")).toBeTruthy();
    await wait(60);
    await settle();

    expect(host.calls.find((c) => c.name === "settings.saveOnlineKey")?.args).toEqual({ key: GOOD_KEY });
    expect(screen.getByText("Key saved. It works.")).toBeTruthy();
    expect(row("api-key").getByText("AIza ···· 9z8y")).toBeTruthy();
    expect(row("api-key").getByText("Works")).toBeTruthy();
    expect(row("api-key").getByRole("button", { name: "Change Gemini API key" })).toBe(document.activeElement);
  });

  it("keeps the field and says 'That key didn't work · Try another' when Gemini refuses it", async () => {
    await openSettings({ key: "works" });

    fireEvent.click(row("api-key").getByRole("button", { name: "Change Gemini API key" }));
    await settle();
    await type("Gemini API key", "AIzaTypo");
    fireEvent.click(row("api-key").getByRole("button", { name: "Save" }));
    await wait(60);
    await settle();

    expect(row("api-key").getByRole("status").textContent).toBe("That key didn't work · Try another");
    expect((screen.getByLabelText("Gemini API key") as HTMLInputElement).value).toBe("AIzaTypo");
    expect(screen.getByLabelText("Gemini API key").getAttribute("aria-invalid")).toBe("true");

    // Typing again clears the complaint, and Cancel keeps the working key.
    await type("Gemini API key", "AIzaTypo2");
    expect(row("api-key").queryByText("That key didn't work · Try another")).toBeNull();
    fireEvent.click(row("api-key").getByRole("button", { name: "Cancel" }));
    await settle();
    expect(row("api-key").getByText("AIza ···· 3f9a")).toBeTruthy();
  });

  it("saves a key that couldn't be checked, and says it will be checked on the next Dictation", async () => {
    await openSettings({ key: "none" });

    fireEvent.click(row("api-key").getByRole("button", { name: "Add Gemini API key" }));
    await settle();
    await type("Gemini API key", `offline-${GOOD_KEY}`);
    fireEvent.keyDown(screen.getByLabelText("Gemini API key"), { key: "Enter" });
    await wait(60);
    await settle();

    expect(screen.getByText(/There's no internet to check it/)).toBeTruthy();
    expect(row("api-key").getByText("Saved")).toBeTruthy();
  });

  it("does not send an empty key", async () => {
    const host = await openSettings({ key: "none" });

    fireEvent.click(row("api-key").getByRole("button", { name: "Add Gemini API key" }));
    await settle();

    expect((row("api-key").getByRole("button", { name: "Save" }) as HTMLButtonElement).disabled).toBe(true);
    fireEvent.keyDown(screen.getByLabelText("Gemini API key"), { key: "Enter" });
    await settle();
    expect(host.calls.some((c) => c.name === "settings.saveOnlineKey")).toBe(false);
  });

  it("Esc cancels the edit and leaves the key as it was", async () => {
    const host = await openSettings({ key: "works" });

    fireEvent.click(row("api-key").getByRole("button", { name: "Change Gemini API key" }));
    await settle();
    fireEvent.keyDown(screen.getByLabelText("Gemini API key"), { key: "Escape" });
    await settle();

    expect(host.calls.some((c) => c.name === "settings.saveOnlineKey")).toBe(false);
    expect(row("api-key").getByText("AIza ···· 3f9a")).toBeTruthy();
  });

  it("removes the key only after the dialog", async () => {
    const host = await openSettings({ key: "works" });

    fireEvent.click(row("api-key").getByRole("button", { name: "Remove Gemini API key" }));
    await settle();
    expect(host.calls.some((c) => c.name === "settings.removeOnlineKey")).toBe(false);
    fireEvent.click(within(screen.getByRole("dialog", { name: "Remove the Gemini key?" })).getByRole("button", { name: "Remove key" }));
    await settle();
    await settle();

    expect(host.calls.some((c) => c.name === "settings.removeOnlineKey")).toBe(true);
    expect(row("api-key").getByText("Not set")).toBeTruthy();
  });

  it("opens the editor when the Overlay's 'Add an API key' lands on the row", async () => {
    const host = createMockHost();
    installSettingsMock(host);
    installTranscriptionMock(host, { key: "none" });
    const bridge = createBridge(host.transport);
    const ready = await bridge.ready();
    render(<Hub bridge={bridge} snapshot={ready} start={{ screen: "settings", row: "api-key" }} />);
    await settle();
    await settle();

    expect(screen.getByLabelText("Gemini API key")).toBeTruthy();
  });
});

describe("Settings, Model (4.1 · 83)", () => {
  const openModels = async () => {
    fireEvent.click(row("online-model").getByRole("button", { name: "Model: Flash-Lite" }));
    await settle();
    return row("online-model").getAllByRole("menuitem");
  };

  it("lists the tested models with a month's cost, then newer ones marked Not tested", async () => {
    await openSettings({ key: "works" });

    const items = (await openModels()).map((item) => item.textContent);

    expect(items).toEqual([
      "Flash-LiteRecommended · ~$1/mo",
      "3.6 Flash~$2/mo",
      "Gemini 3.7 Flash PreviewNewer · Not tested",
      "Custom model…",
    ]);
  });

  it("saves a picked model", async () => {
    const host = await openSettings({ key: "works" });

    fireEvent.click((await openModels())[1]!);
    await settle();

    expect(host.calls.filter((c) => c.name === "settings.pickModel").map((c) => c.args)).toEqual([{ model: "gemini-3.6-flash" }]);
    expect(row("online-model").getByRole("button", { name: "Model: 3.6 Flash" })).toBeTruthy();
  });

  it("checks a custom model, and says when it can't hear audio", async () => {
    await openSettings({ key: "works" });

    fireEvent.click((await openModels()).at(-1)!);
    await settle();
    await type("Custom model", "gemini-text-only");
    fireEvent.click(row("online-model").getByRole("button", { name: "Check and save" }));
    await settle();

    expect(screen.getByText("That model can't hear audio. Pick another.")).toBeTruthy();
    expect(row("online-model").getByLabelText("Custom model")).toBeTruthy();
  });

  it("is hidden in Offline mode", async () => {
    await openSettings({ key: "works", mode: "offline" });

    expect(screen.queryByRole("button", { name: /^Model:/ })).toBeNull();
    expect(document.getElementById(rowDomId("online-model"))?.className).toBe("hub-row-anchor");
  });
});

describe("Settings, Offline models", () => {
  it("starts English only, with the packs and their measured sizes in the menu", async () => {
    await openSettings();

    const button = row("offline-models").getByRole("button", { name: /^Offline language pack:/ });
    expect(button.textContent).toBe("English only");
    fireEvent.click(button);
    await settle();

    expect(screen.getAllByRole("menuitem").map((item) => item.textContent)).toEqual([
      "English only",
      "European languages · 25 languages · 640 MB",
      "All languages · about 99 languages · 989 MB · slower",
    ]);
    expect(screen.getByRole("menuitem", { name: "English only" }).getAttribute("aria-current")).toBe("true");
  });

  it("downloads a picked pack with progress and Cancel, and installs it", async () => {
    const host = await openSettings({ stepMs: 15 });

    fireEvent.click(row("offline-models").getByRole("button", { name: /^Offline language pack:/ }));
    await settle();
    fireEvent.click(screen.getByRole("menuitem", { name: /^European languages/ }));
    await settle();

    expect(host.calls.find((c) => c.name === "settings.pickOfflinePack")?.args).toEqual({ pack: "european" });
    expect(row("offline-models").getByRole("progressbar", { name: "Downloading European languages" })).toBeTruthy();
    expect(row("offline-models").getByRole("button", { name: "Cancel European languages" })).toBe(document.activeElement);
    expect(row("offline-models").getByText(/^European languages · \d+ of 640 MB/)).toBeTruthy();

    await wait(300);
    await settle();

    expect(screen.getByText("European languages installed. Offline now uses it.")).toBeTruthy();
    const button = row("offline-models").getByRole("button", { name: "Offline language pack: European languages" });
    expect(button).toBe(document.activeElement);
    expect(row("offline-models").getByText("European languages installed · 25 languages. Picking another pack replaces it.")).toBeTruthy();
  });

  it("Cancel stops the download and goes back to what was installed", async () => {
    const host = await openSettings({ stepMs: 1000, pack: "european" });

    fireEvent.click(row("offline-models").getByRole("button", { name: /^Offline language pack:/ }));
    await settle();
    fireEvent.click(screen.getByRole("menuitem", { name: /^All languages/ }));
    await settle();
    fireEvent.click(row("offline-models").getByRole("button", { name: "Cancel All languages" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.cancelOfflinePack")).toBe(true);
    expect(row("offline-models").queryByRole("progressbar")).toBeNull();
    expect(row("offline-models").getByRole("button", { name: "Offline language pack: European languages" })).toBeTruthy();
  });

  it("picking English only sends 'none' to remove the extra pack", async () => {
    const host = await openSettings({ pack: "allLanguages" });

    fireEvent.click(row("offline-models").getByRole("button", { name: /^Offline language pack:/ }));
    await settle();
    fireEvent.click(screen.getByRole("menuitem", { name: "English only" }));
    await settle();

    expect(host.calls.find((c) => c.name === "settings.pickOfflinePack")?.args).toEqual({ pack: "none" });
    expect(row("offline-models").getByRole("button", { name: "Offline language pack: English only" })).toBeTruthy();
  });

  it("shows a download in progress on arrival, with its percentage", async () => {
    await openSettings({ download: { pack: "european", fraction: 0.4 } });

    const bar = row("offline-models").getByRole("progressbar", { name: "Downloading European languages" });
    expect(bar.getAttribute("aria-valuenow")).toBe("40");
    expect(row("offline-models").getByText("40%")).toBeTruthy();
  });

  it("says a stopped download stopped, and Try again picks the same pack", async () => {
    const host = await openSettings({ download: { pack: "allLanguages", fraction: 0.3, failed: true }, stepMs: 1000 });

    expect(row("offline-models").getByRole("status").textContent).toBe(
      "The download stopped. Check your internet connection, then try again.",
    );
    fireEvent.click(row("offline-models").getByRole("button", { name: "Try All languages again" }));
    await settle();

    expect(host.calls.find((c) => c.name === "settings.pickOfflinePack")?.args).toEqual({ pack: "allLanguages" });
    expect(row("offline-models").getByRole("progressbar", { name: "Downloading All languages" })).toBeTruthy();
  });
});

// 4.1 · 35: an install still running 4.0's English or European model is offered 4.1's, never switched.
describe("Settings, newer speech model", () => {
  it("offers a 4.0 English install the new model, saying what improves and its size", async () => {
    await openSettings({ speechOffer: true });

    expect(row("default-cleanup").getByText("A newer English model makes about a fifth fewer mistakes, and it's a little faster.")).toBeTruthy();
    expect(row("default-cleanup").getByRole("button", { name: "Get the new English model · 632 MB" })).toBeTruthy();
    expect(row("offline-models").getByRole("button", { name: "Offline language pack: English only" })).toBeTruthy();
  });

  it("offers a 4.0 European pack Parakeet Ultra without a speed claim", async () => {
    await openSettings({ speechOffer: true, pack: "european" });

    expect(row("default-cleanup").getByText("A newer European model makes fewer mistakes.")).toBeTruthy();
    expect(row("default-cleanup").getByRole("button", { name: "Get the new European model · 640 MB" })).toBeTruthy();
  });

  it("downloads the new model with progress and Cancel, then says Offline uses it", async () => {
    const host = await openSettings({ speechOffer: true, stepMs: 15 });

    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Get the new English model · 632 MB" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.acceptSpeechModelOffer")).toBe(true);
    expect(row("offline-models").getByRole("progressbar", { name: "Downloading the new English model" })).toBeTruthy();
    expect(row("offline-models").getByRole("button", { name: "Cancel the new English model" })).toBeTruthy();
    expect(row("offline-models").getByText(/^New English model · \d+ of 632 MB/)).toBeTruthy();

    await wait(300);
    await settle();

    expect(screen.getByText("New English model installed. Offline now uses it.")).toBeTruthy();
    expect(row("default-cleanup").queryByRole("button", { name: /^Get the new/ })).toBeNull();
  });

  it("Try again on a stopped download asks for the new model again, not a pack", async () => {
    const host = await openSettings({ download: { pack: "none", fraction: 0.3, failed: true }, stepMs: 1000 });

    fireEvent.click(row("offline-models").getByRole("button", { name: "Try the new English model again" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.acceptSpeechModelOffer")).toBe(true);
    expect(host.calls.some((c) => c.name === "settings.pickOfflinePack")).toBe(false);
  });

  it("Not now hides the offer and keeps the model that runs", async () => {
    const host = await openSettings({ speechOffer: true });

    fireEvent.click(row("default-cleanup").getByRole("button", { name: "Not now" }));
    await settle();

    expect(host.calls.some((c) => c.name === "settings.dismissSpeechModelOffer")).toBe(true);
    expect(row("default-cleanup").queryByRole("button", { name: /^Get the new/ })).toBeNull();
    expect(host.calls.some((c) => c.name === "settings.acceptSpeechModelOffer")).toBe(false);
  });
});
