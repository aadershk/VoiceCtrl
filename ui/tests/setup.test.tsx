import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { createBridge } from "../src/bridge/bridge";
import { createMockHost } from "../src/bridge/mock";
import type { MockHost } from "../src/bridge/mock";
import { installSetupMock } from "../src/setup/mockSetup";
import type { SetupScenario } from "../src/setup/mockSetup";
import { AI_STUDIO_URL, Setup } from "../src/setup/Setup";

const KEY = "AIzaSyB7Qk2mL0pX4vT9sW1cE8rN6yH3f9a";
const settle = () => act(() => new Promise((resolve) => setTimeout(resolve, 0)));

let open: ReturnType<typeof vi.fn>;
beforeEach(() => {
  open = vi.fn();
  vi.stubGlobal("open", open);
});
afterEach(() => vi.unstubAllGlobals());

async function renderSetup(scenario: SetupScenario = {}): Promise<MockHost> {
  const host = createMockHost();
  installSetupMock(host, { checkDelay: 0, ...scenario });
  const bridge = createBridge(host.transport);
  const app = await bridge.ready();
  const setup = await bridge.call("setup.state", {});
  render(<Setup bridge={bridge} app={app} setup={setup} />);
  return host;
}

const click = (name: string | RegExp) => fireEvent.click(screen.getByRole("button", { name }));
const lastCall = (host: MockHost, name: string) => host.calls.filter((c) => c.name === name).at(-1);

async function toKey() {
  fireEvent.click(screen.getByRole("radio", { name: /Online/ }));
  click("Continue");
  await settle();
}

async function submitKey(key = KEY) {
  fireEvent.change(screen.getByLabelText("Paste it here"), { target: { value: key } });
  click("Continue");
  await settle();
  await settle();
  await settle();
}

async function toReady() {
  await toKey();
  click("Skip for now");
  await settle();
  await settle();
  click("Skip");
  // The hotkey rows ask the host for the keys as they mount: one tick to render, one to answer.
  await settle();
  await settle();
}

/** Offline with the model in: Continue twice reaches Try it out. */
async function toTry(scenario: SetupScenario = {}): Promise<MockHost> {
  const host = await renderSetup({ download: "done", ...scenario });
  fireEvent.click(screen.getByRole("radio", { name: /Offline/ }));
  click("Continue");
  await settle();
  click("Continue");
  await settle();
  return host;
}

/** Levels as the mic preview sends them, 20 a second. */
async function speak(host: MockHost, levels: number[]) {
  await act(async () => {
    for (const level of levels) host.emit("mic.level", { level });
  });
  await settle();
}

/** Presses keys as the mock's page listener hears them: all down, then all up in reverse. */
async function press(...codes: { code: string; key: string }[]) {
  for (const k of codes) fireEvent.keyDown(window, k);
  for (const k of [...codes].reverse()) fireEvent.keyUp(window, k);
  await settle();
  await settle();
}

const AltLeft = { code: "AltLeft", key: "Alt" };
const CtrlLeft = { code: "ControlLeft", key: "Control" };
const ShiftLeft = { code: "ShiftLeft", key: "Shift" };
const MetaLeft = { code: "MetaLeft", key: "Meta" };
const Space = { code: "Space", key: " " };
const KeyL = { code: "KeyL", key: "l" };

describe("Setup", () => {
  it("shows the four steps, the current one marked, and the version", async () => {
    await renderSetup();

    const steps = screen.getAllByRole("listitem").map((li) => li.textContent);
    expect(steps).toEqual(["1Choose how it listens", "2Get the offline models", "3Try it out", "4Finish"]);
    expect(screen.getByText("Choose how it listens").getAttribute("aria-current")).toBe("step");
    expect(screen.getByText("Free and open source · 4.0.0")).toBeTruthy();
  });

  it("renames step 2 after the choice", async () => {
    await renderSetup();

    fireEvent.click(screen.getByRole("radio", { name: /Offline/ }));

    expect(screen.getByText("Get the offline models")).toBeTruthy();
  });

  it("opens AI Studio in the browser and says so", async () => {
    await renderSetup();
    await toKey();

    click(/Open AI Studio/);

    expect(open).toHaveBeenCalledWith(AI_STUDIO_URL, "_blank", "noopener");
    expect(screen.getByRole("button", { name: /Opened in your browser/ })).toBeTruthy();
  });

  it("checks the key through the host and moves on by itself when it works", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const host = await renderSetup({ key: "works" });
      await toKey();
      await submitKey();

      expect(lastCall(host, "setup.checkKey")?.args).toEqual({ key: KEY, provider: "gemini", baseUrl: null, model: null });
      expect(screen.getByText("The key works")).toBeTruthy();

      await act(async () => {
        vi.advanceTimersByTime(700);
      });
      expect(screen.getByText("Say hello")).toBeTruthy();
    } finally {
      vi.useRealTimers();
    }
  });

  it("shows the error for a key that didn't work, then uses it anyway", async () => {
    const host = await renderSetup({ key: "didNotWork" });
    await toKey();
    await submitKey("AIza-bad");

    expect(screen.getByRole("alert").textContent).toContain("That key didn't work.");
    expect(screen.getByLabelText("Paste it here").getAttribute("aria-invalid")).toBe("true");

    click("Use it anyway");
    await settle();
    click("Skip");
    await settle();
    click(/Open VoiceCtrl/);
    await settle();

    expect(lastCall(host, "setup.finish")?.args).toEqual({ listening: "online", apiKey: "AIza-bad", startWithWindows: true, smartCleanup: true, level: null, provider: "gemini", baseUrl: null, model: null });
  });

  it("says the key can't be checked with no internet, and never blocks", async () => {
    await renderSetup({ key: "notChecked" });
    await toKey();
    await submitKey();

    expect(screen.getByText(/so the key can't be checked now/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "Use it anyway" }).hasAttribute("disabled")).toBe(false);
  });

  it("finishes with no key after Skip, and with Start with Windows as switched", async () => {
    const host = await renderSetup();
    await toKey();
    click("Skip for now");
    await settle();
    // No key, so nothing can type yet: Try it out is the mic test only, and no try is started.
    expect(screen.getByText("Say hello")).toBeTruthy();
    expect(lastCall(host, "setup.startTry")).toBeUndefined();
    click("Skip");
    await settle();

    expect(screen.getByText(/No key yet, so VoiceCtrl works offline/)).toBeTruthy();
    fireEvent.click(screen.getByRole("switch", { name: "Start VoiceCtrl with Windows" }));
    click(/Open VoiceCtrl/);
    await settle();

    expect(lastCall(host, "setup.finish")?.args).toEqual({ listening: "online", apiKey: null, startWithWindows: false, smartCleanup: true, level: null, provider: "gemini", baseUrl: null, model: null });
  });

  it("downloads the model on the Offline path, and Continue waits for it", async () => {
    const host = await renderSetup({ download: "hold:312" });
    fireEvent.click(screen.getByRole("radio", { name: /Offline/ }));
    click("Continue");
    await settle();
    await settle();

    expect(lastCall(host, "setup.downloadModel")).toBeTruthy();
    expect(screen.getByText("312 of 632 MB · about 30 s left")).toBeTruthy();
    expect(screen.getByRole("progressbar").getAttribute("aria-valuenow")).toBe("49");
    expect(screen.getByRole("button", { name: "Continue" }).hasAttribute("disabled")).toBe(true);
  });

  it("stops the download on Back and resumes it on the way back in", async () => {
    const host = await renderSetup({ download: "hold:100" });
    fireEvent.click(screen.getByRole("radio", { name: /Offline/ }));
    click("Continue");
    await settle();

    click("Back");
    await settle();
    expect(lastCall(host, "setup.stopDownload")).toBeTruthy();

    click("Continue");
    await settle();
    expect(host.calls.filter((c) => c.name === "setup.downloadModel")).toHaveLength(2);
  });

  it("shows a stopped download with Try again, which resumes it", async () => {
    const host = await renderSetup({ download: "fail:322" });
    fireEvent.click(screen.getByRole("radio", { name: /Offline/ }));
    click("Continue");
    await settle();
    await settle();
    await settle();

    expect(screen.getByRole("alert").textContent).toContain("The download stopped.");
    expect(screen.getByText("322 of 632 MB · stopped")).toBeTruthy();

    click("Try again");
    await settle();
    expect(host.calls.filter((c) => c.name === "setup.downloadModel")).toHaveLength(2);
  });

  it("opens on Offline, recommended with its whole download, then offers How polished with this PC's waits (4.1 · 43)", async () => {
    const host = await renderSetup({ download: "done" });
    const offline = screen.getByRole("radio", { name: /Offline/ });
    expect(offline.getAttribute("aria-checked")).toBe("true");
    expect(offline.textContent).toContain("Recommended");
    expect(offline.textContent).toMatch(/one-time download of about 3\.\d GB/);
    expect(screen.getByRole("radio", { name: /Online/ }).textContent).not.toContain("Recommended");

    click("Continue");
    await settle();
    const levels = within(screen.getByRole("radiogroup", { name: "How polished should your text be?" })).getAllByRole("radio");
    expect(levels).toHaveLength(4);
    const clean = screen.getByRole("radio", { name: /^Clean/ });
    expect(clean.getAttribute("aria-checked")).toBe("true");
    expect(clean.textContent).toContain("Best for this PC");
    expect(clean.textContent).toContain("about 1 s, or about 4 s when it tidies");
    expect(screen.getByRole("radio", { name: /^Polished/ }).textContent).toContain("about 4 s every time");
    const whole = screen.getByText(/A one-time download of about/).textContent;

    // As said needs no Smart cleanup model: the size drops and nothing more downloads.
    fireEvent.click(screen.getByRole("radio", { name: /^As said/ }));
    expect(screen.getByText(/A one-time download of about/).textContent).not.toBe(whole);
    expect(screen.getByText(/A one-time download of about/).textContent).toContain("about 632 MB");
    expect(screen.getByText(/As said needs no Smart cleanup model/)).toBeTruthy();
    click("Continue");
    await settle();
    click("Skip");
    await settle();
    click(/Open VoiceCtrl/);
    await settle();
    expect(lastCall(host, "setup.finish")?.args).toMatchObject({ listening: "offline", smartCleanup: false, level: "verbatim" });
  });

  it("finishes Offline once the model is in, without a key", async () => {
    const host = await renderSetup({ download: "done" });
    fireEvent.click(screen.getByRole("radio", { name: /Offline/ }));
    click("Continue");
    await settle();

    expect(screen.getByText("Installed · 632 MB · ready to use")).toBeTruthy();
    click("Continue");
    await settle();
    click("Skip");
    await settle();
    click(/Open VoiceCtrl/);
    await settle();

    expect(lastCall(host, "setup.finish")?.args).toEqual({ listening: "offline", apiKey: null, startWithWindows: true, smartCleanup: true, level: "standard", provider: "gemini", baseUrl: null, model: null });
  });

  it("shows both default holds with a Change button each, and the hands-free line", async () => {
    await renderSetup();
    await toReady();

    expect(screen.getByText("Hold Left Ctrl + Left Win to talk")).toBeTruthy();
    expect(screen.getByText("Hold Left Win + Left Alt to rewrite")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Change talk keys" })).toBeTruthy();
    expect(screen.getByRole("button", { name: "Change rewrite keys" })).toBeTruthy();
    expect(screen.getByText(/Tap the talk keys twice to talk hands-free/).textContent).toContain("Change any of these later in Settings.");
    expect(screen.queryByText(/double-tap/i)).toBeNull();
    // No forced choice: Open VoiceCtrl is there without touching either row.
    expect((screen.getByRole("button", { name: /Open VoiceCtrl/ }) as HTMLButtonElement).disabled).toBe(false);
  });

  it("changes the talk keys through the host and says what the new keys are", async () => {
    const host = await renderSetup();
    await toReady();

    click("Change talk keys");
    await settle();
    expect(screen.getByRole("status").textContent).toBe("Press your combination");
    await press(AltLeft, Space);

    expect(lastCall(host, "settings.captureKey")?.args).toEqual({ target: "triggerKey" });
    expect(screen.getByText("Hold Left Alt + Space to talk")).toBeTruthy();
  });

  it("changes the rewrite keys", async () => {
    const host = await renderSetup();
    await toReady();

    click("Change rewrite keys");
    await settle();
    await press(CtrlLeft, AltLeft);

    expect(lastCall(host, "settings.captureKey")?.args).toEqual({ target: "rewriteKey" });
    expect(screen.getByText("Hold Left Ctrl + Left Alt to rewrite")).toBeTruthy();
  });

  it("warns right there when Windows owns the combination, and keeps listening", async () => {
    await renderSetup();
    await toReady();

    click("Change talk keys");
    await settle();
    await press(MetaLeft, KeyL);

    expect(screen.getByText("Windows uses that combination itself. Choose another.")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Cancel" })).toBeTruthy();
  });

  it("warns after saving Ctrl + Shift: Windows may switch the input language", async () => {
    await renderSetup();
    await toReady();

    click("Change talk keys");
    await settle();
    await press(CtrlLeft, ShiftLeft);

    expect(screen.getByText("Hold Left Ctrl + Left Shift to talk")).toBeTruthy();
    expect(screen.getByText(/Windows may switch the input language/)).toBeTruthy();
  });

  it("refuses the other hold's keys, right there", async () => {
    await renderSetup();
    await toReady();

    click("Change talk keys");
    await settle();
    await press(MetaLeft, AltLeft);

    expect(screen.getByText("Those are your rewrite keys. Choose other keys.")).toBeTruthy();
    expect(screen.getByText("Hold Left Ctrl + Left Win to talk")).toBeTruthy();
  });

  it("Cancel leaves the keys as they were", async () => {
    await renderSetup();
    await toReady();

    click("Change talk keys");
    await settle();
    click("Cancel");
    await settle();

    expect(screen.getByText("Hold Left Ctrl + Left Win to talk")).toBeTruthy();
  });

  it("drives the window: minimize and close, no maximize on a fixed window", async () => {
    const host = await renderSetup();

    click("Minimize");
    click("Close");

    expect(screen.queryByRole("button", { name: "Maximize" })).toBeNull();
    expect(host.calls.slice(-2).map((c) => c.name)).toEqual(["window.minimize", "window.close"]);
  });

  it("Try it out starts the try with the Offline choice, and stops it on the way out", async () => {
    const host = await toTry();

    expect(screen.getByText("Say hello")).toBeTruthy();
    expect(screen.getByText("Listening…")).toBeTruthy();
    expect(lastCall(host, "setup.startTry")?.args).toEqual({ listening: "offline", apiKey: null, provider: "gemini", baseUrl: null, model: null });

    click("Skip");
    await settle();
    expect(screen.getByText("You're all set")).toBeTruthy();
    expect(lastCall(host, "setup.stopTry")).toBeTruthy();
  });

  it("waits until it hears a voice, then goes to the try, which shows what was typed", async () => {
    const host = await toTry();
    const next = () => screen.getByRole("button", { name: "Continue" }) as HTMLButtonElement;
    expect(next().disabled).toBe(true);

    await speak(host, [0.1, 0.05, 0.12]);
    expect(next().disabled).toBe(true);
    await speak(host, [0.5, 0.4, 0.45, 0.1, 0.6, 0.38, 0.42]);
    expect(screen.getByText("We can hear you")).toBeTruthy();
    expect(next().disabled).toBe(false);

    click("Continue");
    await settle();
    expect(screen.getByText("Hold these keys, say this, then let go:")).toBeTruthy();
    expect(screen.getByText("Left Ctrl")).toBeTruthy();
    expect(screen.getByText("Left Win")).toBeTruthy();
    // 4.1 · 40: the try is hold-the-keys only; double-tap Ctrl brings up the bar, it doesn't talk.
    expect(screen.queryByText(/double-tap/)).toBeNull();

    await act(async () => host.emit("setup.tried", { text: "Can we move tomorrow's meeting to three o'clock?" }));
    await settle();
    expect(screen.getByLabelText("What VoiceCtrl typed").textContent).toBe("Can we move tomorrow's meeting to three o'clock?");
    expect(screen.getByText(/That's it\. Hold the keys in any app/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Skip" })).toBeNull();

    click("Continue");
    await settle();
    expect(screen.getByText("You're all set")).toBeTruthy();
  });

  it("offers the mic list when it hears nothing, and picking one asks the host", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const host = await toTry();
      await act(async () => {
        vi.advanceTimersByTime(5000);
      });

      expect(screen.getByText("We can't hear you. Try another microphone:")).toBeTruthy();
      click(/Microphone:/);
      await settle();
      fireEvent.click(screen.getByRole("menuitem", { name: /USB Microphone \(Yeti\)/ }));
      await settle();
      expect(lastCall(host, "settings.setMicrophone")?.args).toEqual({ id: "{yeti}" });

      await speak(host, [0.5, 0.5, 0.5, 0.5, 0.5, 0.5]);
      expect(screen.getByText("We can hear you")).toBeTruthy();
      expect(screen.queryByText("We can't hear you. Try another microphone:")).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });
});
