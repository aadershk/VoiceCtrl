/**
 * The Setup flow (research 13, spec §7) as a pure reducer: Choose how it listens → key or model →
 * Try it out (4.1 · 25: the mic test, then one try) → You're all set. The page calls the host for the side effects (key check, download, finish);
 * this decides only what shows.
 */
import type { ModelDownloadStatus, OnlineProvider, SetupKeyCheck, SetupListening, SetupSnapshot } from "../bridge/contracts.g";

export type Step = "mode" | "key" | "model" | "try" | "ready";

/** Try it out shows the mic test first, then the try once it has heard you. */
export type TryPhase = "mic" | "try";

export type KeyState = "idle" | "checking" | SetupKeyCheck;

/** How polished (4.1 · 43): the Cleanup Levels by their stored names. */
export type CleanupLevel = "verbatim" | "light" | "standard" | "aggressive";

export interface SetupState {
  step: Step;
  listening: SetupListening;
  /** The Online provider (ticket 60): Gemini unless they pick another. */
  provider: OnlineProvider;
  /** Other's address and model; ignored for the presets. */
  otherBaseUrl: string;
  otherModel: string;
  key: string;
  keyState: KeyState;
  aiStudioOpened: boolean;
  model: ModelDownloadStatus;
  hotkey: string;
  startWithWindows: boolean;
  /** Online listeners' answer to "also work without internet" (the Smart cleanup model). Offline always has it. */
  smartCleanup: boolean;
  /** The Smart cleanup model's download, in bytes. */
  cleanupBytes: number;
  /** How polished, chosen on the Offline step: Clean (standard) unless they pick another. */
  level: CleanupLevel;
  /** About how long a short tidied Dictation takes on this PC, in seconds. */
  cleanedSeconds: number;
  /** This PC is too slow for Offline cleanup in about 4 s: the Online card is suggested (4.1 · 82). */
  suggestOnline: boolean;
  /** Which step 2 was skipped, for the note on the last step. */
  skipped: "key" | "model" | null;
  /** The key Setup finishes with: checked, or used anyway. Null when skipped. */
  usedKey: string | null;
  finishing: boolean;
  tryPhase: TryPhase;
  /** The mic test heard a voice, so Continue is on. */
  heard: boolean;
  /** It heard nothing for a while: the mic list is offered. */
  silent: boolean;
  /** What the last try typed, or null before one. */
  tried: string | null;
}

export type SetupAction =
  | { type: "pick"; listening: SetupListening }
  | { type: "continueFromMode" }
  | { type: "editKey"; key: string }
  | { type: "pickProvider"; provider: OnlineProvider }
  | { type: "editOther"; baseUrl: string; model: string }
  | { type: "openedAiStudio" }
  | { type: "checkingKey" }
  | { type: "keyChecked"; key: string; check: SetupKeyCheck }
  /** Continue with the key: after "The key works" (automatic), or Use it anyway. */
  | { type: "useKey" }
  | { type: "skip" }
  | { type: "back" }
  | { type: "model"; status: ModelDownloadStatus }
  | { type: "continueFromModel" }
  | { type: "startWithWindows"; on: boolean }
  | { type: "smartCleanup"; on: boolean }
  | { type: "level"; level: CleanupLevel }
  | { type: "finishing" }
  | { type: "finishFailed" }
  | { type: "heard" }
  | { type: "micSilent" }
  | { type: "tried"; text: string }
  | { type: "continueFromTry" };

export function initialState(snapshot: SetupSnapshot): SetupState {
  return {
    step: "mode",
    // Offline first (4.1 · 43): no key, nothing leaves the PC, works without internet.
    listening: "offline",
    provider: "gemini",
    otherBaseUrl: "",
    otherModel: "",
    key: "",
    keyState: "idle",
    aiStudioOpened: false,
    model: snapshot.model,
    hotkey: snapshot.hotkey,
    startWithWindows: snapshot.startWithWindows,
    smartCleanup: true,
    cleanupBytes: snapshot.cleanupBytes,
    level: "standard",
    cleanedSeconds: snapshot.cleanedSeconds,
    suggestOnline: snapshot.suggestOnline,
    skipped: null,
    usedKey: null,
    finishing: false,
    tryPhase: "mic",
    heard: false,
    silent: false,
    tried: null,
  };
}

/** What Offline downloads: the speech model, and the Smart cleanup model unless the level is As
 *  said, which keeps every word and needs no model to tidy them. */
export function offlineBytes(state: SetupState, level: CleanupLevel = state.level): number {
  return state.model.totalBytes + (level === "verbatim" ? 0 : state.cleanupBytes);
}

/** How polished's levels in order, with what each does: Setup's cards and Settings' menu (4.1 · 44). */
export const LEVELS: readonly { value: CleanupLevel; label: string; does: string }[] = [
  { value: "verbatim", label: "As said", does: "Every word, “um”s and all" },
  { value: "light", label: "Light", does: "Takes out the “um”s" },
  { value: "standard", label: "Clean", does: "Also fixes grammar" },
  { value: "aggressive", label: "Polished", does: "Also tightens wordy sentences" },
];

/** A level's wait on this PC, before anything is downloaded, so always "about": Light and Clean
 *  tidy only when a Dictation needs it, Polished every time (4.1 · 43). */
export function levelWait(level: CleanupLevel, cleanedSeconds: number): string {
  switch (level) {
    case "verbatim":
      return "About 1 s";
    case "aggressive":
      return `About ${cleanedSeconds} s every time`;
    default:
      return `About 1 s, or about ${cleanedSeconds} s when it tidies`;
  }
}

/** The primary button on the key step: disabled while empty, checking, or about to move on. */
export function keyPrimary(state: SetupState): { label: "Continue" | "Use it anyway"; disabled: boolean } {
  const anyway = state.keyState === "didNotWork" || state.keyState === "notChecked";
  // Other needs its address and model before a key can be checked.
  const otherIncomplete = state.provider === "other" && (state.otherBaseUrl.trim() === "" || state.otherModel.trim() === "");
  return {
    label: anyway ? "Use it anyway" : "Continue",
    disabled: state.key.trim() === "" || otherIncomplete || state.keyState === "checking" || state.keyState === "works",
  };
}

/** Step 2's rail label follows the choice. */
export function stepTwoLabel(listening: SetupListening): string {
  return listening === "offline" ? "Get the offline models" : "Connect your Online provider";
}

export function railIndex(step: Step): 1 | 2 | 3 | 4 {
  return step === "mode" ? 1 : step === "try" ? 3 : step === "ready" ? 4 : 2;
}

/** The try needs something to type with: the key that was given, or the downloaded model. */
export function canTry(state: SetupState): boolean {
  return state.skipped === null;
}

/** A reading at or above this (-40 dBFS on the meter's -50..0 dB scale) counts as voice. Speech
 * played into a laptop's array mic peaked at 0.2 to 0.3 in the real app (4.1 · 25), so the bar is
 * set for soft speech; a quiet room and a fan stay near 0.1 or below. */
export const VOICE_LEVEL = 0.2;

/** This many voice readings (20 a second, so about 0.3 s of speech, not necessarily in a row)
 * and the mic test has heard you. */
export const HEARD_READINGS = 6;

/** The mic test counts voice readings until it has heard you; quiet readings don't reset it. */
export function countVoice(readings: number, level: number): number {
  return level >= VOICE_LEVEL ? readings + 1 : readings;
}

/** Nothing heard for this long, and the mic test offers the mic list. */
export const SILENT_AFTER_MS = 5000;

export function setupReducer(state: SetupState, action: SetupAction): SetupState {
  switch (action.type) {
    case "pick":
      return state.step === "mode" ? { ...state, listening: action.listening } : state;

    case "continueFromMode":
      return { ...state, step: state.listening === "online" ? "key" : "model" };

    case "editKey":
      return { ...state, key: action.key, keyState: "idle" };

    case "pickProvider":
      // Another provider's key is another key: the field starts over.
      return state.provider === action.provider || state.keyState === "checking"
        ? state
        : { ...state, provider: action.provider, key: "", keyState: "idle", aiStudioOpened: false };

    case "editOther":
      return { ...state, otherBaseUrl: action.baseUrl, otherModel: action.model, keyState: "idle" };

    case "openedAiStudio":
      return { ...state, aiStudioOpened: true };

    case "checkingKey":
      return { ...state, keyState: "checking" };

    case "keyChecked":
      // A check that comes back after the user edited the key, went Back or skipped is stale.
      if (state.step !== "key" || state.keyState !== "checking" || state.key !== action.key) return state;
      return { ...state, keyState: action.check };

    case "useKey":
      if (state.step !== "key") return state;
      if (state.keyState !== "works" && state.keyState !== "didNotWork" && state.keyState !== "notChecked") return state;
      return { ...state, step: "try", skipped: null, usedKey: state.key.trim() };

    case "skip":
      if (state.step === "key") return { ...state, step: "try", skipped: "key", usedKey: null, keyState: "idle" };
      if (state.step === "model") return { ...state, step: "try", skipped: state.model.state === "done" ? null : "model" };
      if (state.step === "try") return { ...state, step: "ready" };
      return state;

    case "back":
      switch (state.step) {
        case "key":
        case "model":
          return { ...state, step: "mode", keyState: state.keyState === "checking" ? "idle" : state.keyState };
        case "ready":
          return { ...state, step: "try" };
        case "try":
          return {
            ...state,
            step: state.listening === "online" ? "key" : "model",
            // The mic stays proven, but the try starts over with whatever they choose next.
            tryPhase: "mic",
            tried: null,
            // A key that worked is checked again on Continue; a failed state stays visible.
            keyState: state.keyState === "works" ? "idle" : state.keyState,
          };
        default:
          return state;
      }

    case "model":
      return { ...state, model: action.status };

    case "continueFromModel":
      return state.step === "model" && state.model.state === "done" ? { ...state, step: "try", skipped: null } : state;

    case "startWithWindows":
      return { ...state, startWithWindows: action.on };

    case "smartCleanup":
      return { ...state, smartCleanup: action.on };

    case "level":
      return state.step === "model" ? { ...state, level: action.level } : state;

    case "finishing":
      return { ...state, finishing: true };

    case "finishFailed":
      return { ...state, finishing: false };

    case "heard":
      return state.step === "try" ? { ...state, heard: true, silent: false } : state;

    case "micSilent":
      return state.step === "try" && !state.heard ? { ...state, silent: true } : state;

    case "tried":
      // A Dictation made during the mic test proves the mic too, and shows as the try.
      return state.step === "try" && canTry(state)
        ? { ...state, tried: action.text, heard: true, silent: false, tryPhase: "try" }
        : state;

    case "continueFromTry":
      if (state.step !== "try") return state;
      if (state.tryPhase === "try") return { ...state, step: "ready" };
      if (!state.heard) return state;
      return canTry(state) ? { ...state, tryPhase: "try" } : { ...state, step: "ready" };
  }
}

/** The note on the last step when step 2 was skipped. */
export function skipNote(state: SetupState): string | null {
  if (state.skipped === "key") {
    return "No key yet, so VoiceCtrl works offline until you add one in Settings. The offline model downloads on your first Dictation.";
  }
  if (state.skipped === "model") return "The offline model downloads the first time you dictate.";
  return null;
}
