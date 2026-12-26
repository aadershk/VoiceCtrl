import { describe, expect, it } from "vitest";
import type { ModelDownloadStatus, SetupSnapshot } from "../src/bridge/contracts.g";
import { canTry, countVoice, HEARD_READINGS, initialState, keyPrimary, levelWait, offlineBytes, railIndex, setupReducer, skipNote } from "../src/setup/flow";
import type { SetupAction, SetupState } from "../src/setup/flow";
import { downloadLine, downloadPercent, timeLeft } from "../src/setup/format";

const MiB = 1024 * 1024;
const idle: ModelDownloadStatus = { state: "idle", bytes: 0, totalBytes: 700 * MiB, bytesPerSecond: 0 };
const snapshot: SetupSnapshot = {
  hotkey: "Ctrl",
  startWithWindows: true,
  model: idle,
  cleanupBytes: 2_516_680_038,
  cleanedSeconds: 4,
  suggestOnline: false,
};

const run = (actions: SetupAction[], from: SetupState = initialState(snapshot)) => actions.reduce(setupReducer, from);

describe("Setup flow", () => {
  it("starts on step 1 with Offline picked, Clean as the level, and Start with Windows on (4.1 · 43)", () => {
    const state = initialState(snapshot);
    expect(state).toMatchObject({ step: "mode", listening: "offline", level: "standard", startWithWindows: true });
    expect(railIndex(state.step)).toBe(1);
  });

  it("goes to the key for Online and to the model for Offline", () => {
    expect(run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }]).step).toBe("key");
    expect(run([{ type: "pick", listening: "offline" }, { type: "continueFromMode" }]).step).toBe("model");
  });

  it("keeps Continue off while the key is empty, checking, or has just worked", () => {
    const key = run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }]);
    expect(keyPrimary(key)).toEqual({ label: "Continue", disabled: true });

    const typed = run([{ type: "editKey", key: "AIza123" }], key);
    expect(keyPrimary(typed).disabled).toBe(false);
    expect(keyPrimary(run([{ type: "checkingKey" }], typed)).disabled).toBe(true);
    expect(keyPrimary(run([{ type: "checkingKey" }, { type: "keyChecked", key: "AIza123", check: "works" }], typed)).disabled).toBe(true);
  });

  it("offers Use it anyway when the key didn't work or couldn't be checked, and editing clears it", () => {
    const typed = run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }, { type: "editKey", key: "AIzabad" }, { type: "checkingKey" }]);
    for (const check of ["didNotWork", "notChecked"] as const) {
      const checked = run([{ type: "keyChecked", key: "AIzabad", check }], typed);
      expect(keyPrimary(checked)).toEqual({ label: "Use it anyway", disabled: false });
      expect(run([{ type: "useKey" }], checked)).toMatchObject({ step: "try", usedKey: "AIzabad", skipped: null });
      expect(run([{ type: "editKey", key: "AIzabad2" }], checked).keyState).toBe("idle");
    }
  });

  it("ignores a key check that comes back after the key changed or the user went Back", () => {
    const checking = run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }, { type: "editKey", key: "one" }, { type: "checkingKey" }]);
    const edited = run([{ type: "editKey", key: "two" }, { type: "keyChecked", key: "one", check: "works" }], checking);
    expect(edited.keyState).toBe("idle");

    const back = run([{ type: "back" }, { type: "keyChecked", key: "one", check: "works" }], checking);
    expect(back).toMatchObject({ step: "mode", keyState: "idle" });
  });

  it("does not move on by itself unless the key worked", () => {
    const typed = run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }, { type: "editKey", key: "AIza" }]);
    expect(run([{ type: "useKey" }], typed).step).toBe("key");
  });

  it("skipping the key reaches Try it out with no try, and the last step with the key note", () => {
    const state = run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }, { type: "editKey", key: "AIza" }, { type: "skip" }]);
    expect(state).toMatchObject({ step: "try", skipped: "key", usedKey: null });
    expect(canTry(state)).toBe(false);
    expect(skipNote(state)).toMatch(/^No key yet/);

    // The mic test still runs; once it hears you, Continue goes straight to the last step.
    expect(run([{ type: "heard" }, { type: "continueFromTry" }], state).step).toBe("ready");
  });

  it("skipping the model notes it, unless the model was already done", () => {
    const toModel: SetupAction[] = [{ type: "pick", listening: "offline" }, { type: "continueFromMode" }];
    expect(skipNote(run([...toModel, { type: "skip" }]))).toBe("The offline model downloads the first time you dictate.");

    const done = { ...idle, state: "done" as const, bytes: idle.totalBytes };
    expect(run([...toModel, { type: "model", status: done }, { type: "skip" }]).skipped).toBeNull();
  });

  it("enables Continue on the model step only once it is done", () => {
    const model = run([{ type: "pick", listening: "offline" }, { type: "continueFromMode" }]);
    expect(run([{ type: "continueFromModel" }], model).step).toBe("model");

    const done = run([{ type: "model", status: { ...idle, state: "done", bytes: idle.totalBytes } }, { type: "continueFromModel" }], model);
    expect(done).toMatchObject({ step: "try", skipped: null });
    expect(canTry(done)).toBe(true);
  });

  it("Back from Try it out returns to the step 2 that was chosen, and a worked key is checked again", () => {
    const ready = run([
      { type: "pick", listening: "online" },
      { type: "continueFromMode" },
      { type: "editKey", key: "AIza-good-key-000000" },
      { type: "checkingKey" },
      { type: "keyChecked", key: "AIza-good-key-000000", check: "works" },
      { type: "useKey" },
    ]);
    expect(run([{ type: "back" }], ready)).toMatchObject({ step: "key", keyState: "idle", key: "AIza-good-key-000000" });

    const offlineReady = run([{ type: "pick", listening: "offline" }, { type: "continueFromMode" }, { type: "skip" }]);
    expect(run([{ type: "back" }], offlineReady).step).toBe("model");
  });

  it("Back from the last step returns to Try it out", () => {
    const offlineReady = run([{ type: "pick", listening: "offline" }, { type: "continueFromMode" }, { type: "skip" }, { type: "skip" }]);
    expect(offlineReady.step).toBe("ready");
    expect(railIndex(offlineReady.step)).toBe(4);
    expect(run([{ type: "back" }], offlineReady).step).toBe("try");
  });

  it("Offline's download follows How polished: As said leaves out the Smart cleanup model (4.1 · 43)", () => {
    const model = run([{ type: "continueFromMode" }]);
    expect(model.step).toBe("model");
    expect(offlineBytes(model)).toBe(idle.totalBytes + snapshot.cleanupBytes);

    const asSaid = run([{ type: "level", level: "verbatim" }], model);
    expect(asSaid.level).toBe("verbatim");
    expect(offlineBytes(asSaid)).toBe(idle.totalBytes);
    // Step 1 always says the whole size, whatever level comes later.
    expect(offlineBytes(asSaid, "standard")).toBe(idle.totalBytes + snapshot.cleanupBytes);
  });

  it("changes the level only on the Offline step", () => {
    expect(run([{ type: "level", level: "aggressive" }]).level).toBe("standard");
  });

  it("says each level's wait on this PC as an estimate", () => {
    expect(levelWait("verbatim", 4)).toBe("About 1 s");
    expect(levelWait("light", 4)).toBe("About 1 s, or about 4 s when it tidies");
    expect(levelWait("standard", 3)).toBe("About 1 s, or about 3 s when it tidies");
    expect(levelWait("aggressive", 4)).toBe("About 4 s every time");
  });

  it("can't change the choice once past step 1", () => {
    const key = run([{ type: "pick", listening: "online" }, { type: "continueFromMode" }, { type: "pick", listening: "offline" }]);
    expect(key.listening).toBe("online");
  });
});

describe("Setup download text", () => {
  const at = (mb: number, state: ModelDownloadStatus["state"], rate = 10 * MiB): ModelDownloadStatus => ({
    state,
    bytes: mb * MiB,
    totalBytes: 700 * MiB,
    bytesPerSecond: rate,
  });

  it("writes the board's lines", () => {
    expect(downloadLine(at(312, "downloading"))).toBe("312 of 700 MB · about 40 s left");
    expect(downloadLine(at(322, "failed"))).toBe("322 of 700 MB · stopped");
    expect(downloadLine(at(700, "done"))).toBe("Installed · 700 MB · ready to use");
  });

  it("leaves the time out until there is a rate", () => {
    expect(downloadLine(at(0, "downloading", 0))).toBe("0 of 700 MB");
  });

  it("rounds the time left", () => {
    expect(timeLeft(400 * MiB, 2 * MiB)).toBe("about 3 min left");
    expect(timeLeft(3 * MiB, 10 * MiB)).toBe("about 5 s left");
    expect(timeLeft(0, 10 * MiB)).toBeNull();
  });

  it("holds the percentage at 99 until the host says done", () => {
    expect(downloadPercent(at(700, "downloading"))).toBe(99);
    expect(downloadPercent(at(750, "downloading"))).toBe(99);
    expect(downloadPercent(at(700, "done"))).toBe(100);
    expect(downloadPercent(at(322, "failed"))).toBe(46);
  });
});

describe("Setup flow, Smart cleanup answer", () => {
  it("defaults to downloading the model and follows the switch", () => {
    expect(initialState(snapshot).smartCleanup).toBe(true);
    expect(run([{ type: "smartCleanup", on: false }]).smartCleanup).toBe(false);
  });
});

describe("Setup flow, Try it out (4.1 · 25)", () => {
  const done = { ...idle, state: "done" as const, bytes: idle.totalBytes };
  const atTry = run([{ type: "pick", listening: "offline" }, { type: "continueFromMode" }, { type: "model", status: done }, { type: "continueFromModel" }]);

  it("opens on the mic test, step 3, with Continue off until it hears you", () => {
    expect(atTry).toMatchObject({ step: "try", tryPhase: "mic", heard: false, silent: false, tried: null });
    expect(railIndex(atTry.step)).toBe(3);
    expect(run([{ type: "continueFromTry" }], atTry)).toEqual(atTry);
  });

  it("goes from the mic test to the try, then to the last step", () => {
    const trying = run([{ type: "heard" }, { type: "continueFromTry" }], atTry);
    expect(trying).toMatchObject({ step: "try", tryPhase: "try" });
    const tried = run([{ type: "tried", text: "Can we move it?" }], trying);
    expect(tried.tried).toBe("Can we move it?");
    expect(run([{ type: "continueFromTry" }], tried).step).toBe("ready");
  });

  it("offers the mic list after the silence, and hearing you takes it away", () => {
    const silent = run([{ type: "micSilent" }], atTry);
    expect(silent.silent).toBe(true);
    expect(run([{ type: "heard" }], silent)).toMatchObject({ heard: true, silent: false });
    // Silence after it already heard you changes nothing.
    expect(run([{ type: "heard" }, { type: "micSilent" }], atTry).silent).toBe(false);
  });

  it("takes a Dictation made during the mic test as the try, and as proof of the mic", () => {
    expect(run([{ type: "tried", text: "Hello." }], atTry)).toMatchObject({ tryPhase: "try", heard: true, tried: "Hello." });
  });

  it("Skip goes to the last step from either part", () => {
    expect(run([{ type: "skip" }], atTry).step).toBe("ready");
    expect(run([{ type: "heard" }, { type: "continueFromTry" }, { type: "skip" }], atTry).step).toBe("ready");
  });

  it("starts the try over after Back, but remembers the mic", () => {
    const back = run([{ type: "tried", text: "Hello." }, { type: "back" }], atTry);
    expect(back).toMatchObject({ step: "model", tryPhase: "mic", tried: null, heard: true });
  });

  it("hears you after enough loud readings, quiet ones in between or not", () => {
    const levels = [0.5, 0.05, 0.4, 0.6, 0.1, 0.35, 0.3, 0.02, 0.45];
    const counts = levels.reduce<number[]>((all, level) => [...all, countVoice(all.at(-1) ?? 0, level)], []);
    expect(counts.at(-1)).toBe(HEARD_READINGS + 0);
    expect(counts.findIndex((n) => n >= HEARD_READINGS)).toBe(8);
    // A quiet room never gets there; soft speech does.
    expect(Array.from({ length: 200 }, () => 0.15).reduce(countVoice, 0)).toBe(0);
    expect(Array.from({ length: HEARD_READINGS }, () => 0.22).reduce(countVoice, 0)).toBe(HEARD_READINGS);
  });
});
