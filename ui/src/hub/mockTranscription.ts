/**
 * The Settings page's Transcription group: fake host commands (spec §6), for `npm run dev`, Vitest
 * and the Playwright visual tests. The pack sizes are the measured downloads (ticket 22). A key of
 * 20 or more characters "works", as in the Setup mock; one starting "offline" can't be checked.
 */
import type { MockHost } from "../bridge/mock";
import type {
  ApiKeyState,
  ModelDownloadStatus,
  ModelOption,
  ModelRow,
  OfflinePack,
  OfflinePackInfo,
  OnlineProvider,
  TranscriptionModePreference,
  TranscriptionSettingsView,
} from "../bridge/contracts.g";

export const MOCK_PACKS: readonly OfflinePackInfo[] = [
  { pack: "european", bytes: 670_576_831, languages: 25, slower: false },
  { pack: "allLanguages", bytes: 1_036_613_791, languages: 99, slower: true },
];

/** 4.1's English model, Parakeet Unified (4.1 · 35). */
export const MOCK_ENGLISH_BYTES = 663_043_117;

/** Standard, the one Smart cleanup model (4.1 · 79): Gemma 4 E2B plus the llama.cpp server. */
export const MOCK_SMART_BYTES = 3_126_137_190;

export interface TranscriptionScenario {
  key?: ApiKeyState;
  /** The chosen Online provider (ticket 60); Gemini by default. */
  provider?: OnlineProvider;
  mode?: TranscriptionModePreference;
  cleanup?: string;
  /** The installed extra pack. */
  pack?: OfflinePack;
  /** A pack part-way down, held still for screenshots: `european:0.4`. */
  download?: { pack: OfflinePack; fraction: number; failed?: boolean };
  /** Smart cleanup: the switch, whether a model runs, and Standard part-way down. */
  smart?: {
    on?: boolean;
    installed?: boolean;
    /** The model that runs is Better or 4.0's Standard, cleaning until Standard is in (4.1 · 79). */
    retired?: boolean;
    download?: { fraction: number; failed?: boolean };
    lighterLong?: boolean;
  };
  /** The install runs 4.0's speech model for its pack, so 4.1's is offered (4.1 · 35). */
  speechOffer?: boolean;
  /** How this PC's measured speed fits How polished (4.1 · 82): Polished too slow, or Online suggested. */
  fit?: "clean" | "online";
  /** How often a picked pack's fake download advances, in ms. */
  stepMs?: number;
}

const PACKS: readonly OfflinePack[] = ["none", "european", "allLanguages"];

/** Reads a scenario from the page URL, e.g. `hub.html?screen=settings&key=rejected&dl=european:0.4`. */
export function transcriptionScenarioFromQuery(search: string): TranscriptionScenario {
  const q = new URLSearchParams(search);
  const scenario: TranscriptionScenario = {};
  const key = q.get("key");
  if (key === "none" || key === "saved" || key === "works" || key === "rejected") scenario.key = key;
  const provider = q.get("provider");
  if (provider === "gemini" || provider === "nvidia" || provider === "openAi" || provider === "other") scenario.provider = provider;
  const mode = q.get("mode");
  if (mode === "auto" || mode === "online" || mode === "offline") scenario.mode = mode;
  const cleanup = q.get("cleanup");
  if (cleanup) scenario.cleanup = cleanup;
  const pack = q.get("pack");
  if (pack && PACKS.includes(pack as OfflinePack)) scenario.pack = pack as OfflinePack;
  for (const [name, failed] of [["dl", false], ["dlFailed", true]] as const) {
    const [downloadPack, fraction] = (q.get(name) ?? "").split(":");
    if (downloadPack && PACKS.includes(downloadPack as OfflinePack)) {
      scenario.download = { pack: downloadPack as OfflinePack, fraction: Number(fraction ?? 0.4), failed };
    }
  }
  // smart=off|on, or retired: Better still cleans while Standard downloads (4.1 · 79).
  const smart = q.get("smart");
  if (smart === "off") scenario.smart = { on: false, installed: false };
  else if (smart === "on") scenario.smart = { installed: true };
  else if (smart === "retired") scenario.smart = { installed: true, retired: true, download: { fraction: 0.4 } };
  // smartDl=0.4, smartDlFailed=0.3: Standard part-way down with nothing to clean meanwhile.
  for (const [name, failed] of [["smartDl", false], ["smartDlFailed", true]] as const) {
    const fraction = q.get(name);
    if (fraction) scenario.smart = { installed: false, download: { fraction: Number(fraction), failed } };
  }
  // smartLighter=1: long Dictations get the lighter cleanup here (4.1 · 17).
  if (q.get("smartLighter") === "1") scenario.smart = { ...scenario.smart, lighterLong: true };
  // 4.1 · 35: speechOffer=1 (a 4.0 install's English or, with pack=european, European model).
  if (q.get("speechOffer") === "1") scenario.speechOffer = true;
  // 4.1 · 82: fit=clean (Polished slower than this PC suits) or fit=online (Online suggested too).
  const fit = q.get("fit");
  if (fit === "clean" || fit === "online") scenario.fit = fit;
  const step = q.get("step");
  if (step) scenario.stepMs = Number(step);
  return scenario;
}

const maskOf = (key: string) => (key.length >= 16 ? `${key.slice(0, 4)} ···· ${key.slice(-4)}` : "····");

const packBytes = (pack: OfflinePack) => (pack === "none" ? MOCK_ENGLISH_BYTES : (MOCK_PACKS.find((p) => p.pack === pack)?.bytes ?? 0));

function downloadStatus(pack: OfflinePack, fraction: number, failed = false): ModelDownloadStatus {
  const total = packBytes(pack);
  // Rounded up, so a fixture at 0.4 reads 40% (the page floors the percentage).
  return { state: failed ? "failed" : "downloading", bytes: Math.ceil(total * fraction), totalBytes: total, bytesPerSecond: failed ? 0 : 6_000_000 };
}

function smartDownloadStatus(fraction: number, failed = false): ModelDownloadStatus {
  const total = MOCK_SMART_BYTES;
  return { state: failed ? "failed" : "downloading", bytes: Math.ceil(total * fraction), totalBytes: total, bytesPerSecond: failed ? 0 : 12_000_000 };
}

/** The tested models per provider, as the host's preset table lists them (4.1 · 83). */
const MODEL_RECOMMENDED: Record<OnlineProvider, string> = {
  gemini: "gemini-3.5-flash-lite",
  nvidia: "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning",
  openAi: "gpt-audio-1.5",
  other: "",
};

function modelRow(provider: OnlineProvider, picked: string): ModelRow | null {
  const tested: ModelOption[] = {
    gemini: [
      { id: "gemini-3.5-flash-lite", name: "Flash-Lite", note: "Recommended · ~$1/mo", tested: true },
      { id: "gemini-3.6-flash", name: "3.6 Flash", note: "~$2/mo", tested: true },
    ],
    nvidia: [{ id: MODEL_RECOMMENDED.nvidia, name: "Nemotron 3 Nano Omni", note: "Recommended · Free to try", tested: true }],
    openAi: [{ id: "gpt-audio-1.5", name: "GPT Audio 1.5", note: "Recommended · ~$10/mo", tested: true }],
    other: [],
  }[provider];
  if (tested.length === 0) return null;
  const options = tested.some((o) => o.id === picked) ? tested : [...tested, { id: picked, name: picked, note: null, tested: false }];
  return { picked, options };
}

/** A saved key's mask for each provider, as the host would show it. */
const MOCK_MASKS: Record<OnlineProvider, string> = {
  gemini: "AIza ···· 3f9a",
  nvidia: "nvap ···· 8dE2",
  openAi: "sk-p ···· 41xQ",
  other: "gsk_ ···· 7m2P",
};

export function installTranscriptionMock(host: MockHost, scenario: TranscriptionScenario = {}): void {
  const keyState = scenario.key ?? "works";
  const provider = scenario.provider ?? "gemini";
  // Each provider keeps its own key: the chosen one's state is the scenario's, the others have none.
  const keys: Record<OnlineProvider, { state: ApiKeyState; mask: string | null }> = {
    gemini: { state: "none", mask: null },
    nvidia: { state: "none", mask: null },
    openAi: { state: "none", mask: null },
    other: { state: "none", mask: null },
  };
  keys[provider] = { state: keyState, mask: keyState === "none" ? null : MOCK_MASKS[provider] };
  const savedKeys = () => (Object.keys(keys) as OnlineProvider[]).filter((p) => keys[p].state !== "none");
  let view: TranscriptionSettingsView = {
    mode: scenario.mode ?? "auto",
    defaultCleanup: scenario.cleanup ?? "standard",
    provider,
    keyState,
    keyMask: keys[provider].mask,
    other: provider === "other"
      ? { baseUrl: "https://api.groq.com/openai/v1", model: "whisper-large-v3-turbo", audio: "none", textModel: "" }
      : { baseUrl: "", model: "", audio: "unknown", textModel: "" },
    savedKeys: savedKeys(),
    installedPack: scenario.pack ?? "none",
    downloadingPack: scenario.download?.pack ?? null,
    download: scenario.download ? downloadStatus(scenario.download.pack, scenario.download.fraction, scenario.download.failed) : null,
    packs: [...MOCK_PACKS],
    speechModelOffer: scenario.speechOffer && !scenario.download ? { pack: scenario.pack ?? "none", bytes: packBytes(scenario.pack ?? "none") } : null,
    smartCleanup: scenario.smart?.on ?? true,
    smartCleanupInstalled: scenario.smart?.installed ?? false,
    smartCleanupRetired: scenario.smart?.retired ?? false,
    smartCleanupDownloading: scenario.smart?.download !== undefined,
    smartCleanupDownload: scenario.smart?.download ? smartDownloadStatus(scenario.smart.download.fraction, scenario.smart.download.failed) : null,
    smartCleanupBytes: MOCK_SMART_BYTES,
    smartCleanupLighterLong: scenario.smart?.lighterLong ?? false,
    // 4.1 · 44: a 4-core laptop waits about 4 s for a tidied Dictation.
    cleanedSeconds: 4,
    model: modelRow(provider, MODEL_RECOMMENDED[provider]),
    pricierFallback: null,
    polishedSlow: scenario.fit !== undefined,
    suggestOnline: scenario.fit === "online",
  };
  const save = (patch: Partial<TranscriptionSettingsView>) => {
    view = { ...view, ...patch };
    host.emit("settings.transcription", { transcription: view });
  };

  let timer: ReturnType<typeof setInterval> | undefined;
  const stopDownload = () => {
    clearInterval(timer);
    timer = undefined;
  };

  host.handle("settings.getTranscription", () => view);
  host.handle("settings.setMode", ({ mode }) => {
    save({ mode });
    return null;
  });
  // As the host does (4.1 · 44): outside Online, As said turns the model off and the other levels
  // turn it back on, downloading it only once the size was agreed.
  host.handle("settings.setDefaultCleanup", ({ level, download }) => {
    if (view.mode === "online") {
      save({ defaultCleanup: level });
      return null;
    }
    const hasModel = view.smartCleanupInstalled || view.smartCleanupDownloading;
    const on = level !== "verbatim" && (view.smartCleanup || hasModel || download);
    save({ defaultCleanup: level, smartCleanup: on });
    if (on && download && !hasModel) startSmartDownload();
    return null;
  });

  const showKey = (patch: Partial<TranscriptionSettingsView> = {}) => {
    const chosen = patch.provider ?? view.provider;
    save({ ...patch, keyState: keys[chosen].state, keyMask: keys[chosen].mask, savedKeys: savedKeys() });
  };

  host.handle("settings.setProvider", ({ provider: next }) => {
    showKey({ provider: next, model: modelRow(next, MODEL_RECOMMENDED[next]) });
    return null;
  });
  host.handle("settings.saveOnlineKey", async ({ key }) => {
    // Long enough for "Checking the key" to be seen and tested.
    await new Promise((resolve) => setTimeout(resolve, 30));
    const text = key.trim();
    if (text.length < 20) return { check: "didNotWork" };
    const works = !text.startsWith("offline");
    keys[view.provider] = { state: works ? "works" : "saved", mask: maskOf(text) };
    showKey();
    return { check: works ? "works" : "notChecked" };
  });
  host.handle("settings.removeOnlineKey", () => {
    keys[view.provider] = { state: "none", mask: null };
    showKey();
    return null;
  });
  // The Model row (4.1 · 83): a newer model from the provider's list, and a custom one that the
  // check passes unless its name says it can't hear ("text" in it).
  host.handle("settings.newerModels", () =>
    view.provider === "gemini" ? { models: [{ id: "gemini-3.7-flash-preview", name: "Gemini 3.7 Flash Preview", note: null, tested: false }] } : { models: [] },
  );
  host.handle("settings.pickModel", ({ model }) => {
    const check = view.model?.options.some((o) => o.id === model) || model.startsWith("gemini-3.7") ? null
      : model.includes("text") ? "cantHearAudio" : "works";
    if (check === null || check === "works") save({ model: modelRow(view.provider, model) });
    return { check };
  });
  host.handle("settings.setOtherProvider", ({ baseUrl, model, textModel }) => {
    if (!/^https?:\/\//.test(baseUrl.trim())) throw new Error("The address must start with https://");
    save({ other: { baseUrl: baseUrl.trim(), model: model.trim(), textModel: textModel.trim(), audio: "unknown" } });
    return { check: keys.other.state === "none" ? null : "works" };
  });

  host.handle("settings.pickOfflinePack", ({ pack }) => {
    stopDownload();
    if (pack === view.installedPack) {
      save({ downloadingPack: null, download: null });
      return null;
    }
    if (pack === "none") {
      save({ installedPack: "none", downloadingPack: null, download: null });
      return null;
    }
    let fraction = 0;
    save({ downloadingPack: pack, download: downloadStatus(pack, 0) });
    timer = setInterval(() => {
      fraction += 0.1;
      if (fraction >= 1) {
        stopDownload();
        save({ installedPack: pack, downloadingPack: null, download: null });
        return;
      }
      save({ download: downloadStatus(pack, fraction) });
    }, scenario.stepMs ?? 300);
    return null;
  });
  // 4.1 · 35: the offer downloads the installed pack's new model in place of 4.0's.
  host.handle("settings.acceptSpeechModelOffer", () => {
    stopDownload();
    const pack = view.installedPack;
    let fraction = 0;
    save({ speechModelOffer: null, downloadingPack: pack, download: downloadStatus(pack, 0) });
    timer = setInterval(() => {
      fraction += 0.1;
      if (fraction >= 1) {
        stopDownload();
        save({ downloadingPack: null, download: null });
        return;
      }
      save({ download: downloadStatus(pack, fraction) });
    }, scenario.stepMs ?? 300);
    return null;
  });
  host.handle("settings.dismissSpeechModelOffer", () => {
    save({ speechModelOffer: null });
    return null;
  });
  host.handle("settings.dismissOnlineSuggestion", () => {
    save({ suggestOnline: false });
    return null;
  });
  let smartTimer: ReturnType<typeof setInterval> | undefined;
  const stopSmartDownload = () => {
    clearInterval(smartTimer);
    smartTimer = undefined;
  };
  const startSmartDownload = () => {
    stopSmartDownload();
    let fraction = 0;
    save({ smartCleanupDownloading: true, smartCleanupDownload: smartDownloadStatus(0) });
    smartTimer = setInterval(() => {
      fraction += 0.1;
      if (fraction >= 1) {
        stopSmartDownload();
        save({ smartCleanup: true, smartCleanupInstalled: true, smartCleanupRetired: false, smartCleanupDownloading: false, smartCleanupDownload: null });
        return;
      }
      save({ smartCleanupDownload: smartDownloadStatus(fraction) });
    }, scenario.stepMs ?? 300);
  };
  host.handle("settings.setSmartCleanup", ({ on }) => {
    save({ smartCleanup: on });
    if (on && !view.smartCleanupInstalled && !view.smartCleanupDownloading) startSmartDownload();
    return null;
  });
  host.handle("settings.retrySmartCleanup", () => {
    startSmartDownload();
    return null;
  });
  host.handle("settings.cancelSmartCleanup", () => {
    stopSmartDownload();
    save({ smartCleanupDownloading: false, smartCleanupDownload: null });
    return null;
  });
  host.handle("settings.removeSmartCleanup", () => {
    stopSmartDownload();
    save({ smartCleanup: false, smartCleanupInstalled: false, smartCleanupRetired: false, smartCleanupDownloading: false, smartCleanupDownload: null });
    return null;
  });
  host.handle("settings.cancelOfflinePack", () => {
    stopDownload();
    save({ downloadingPack: null, download: null });
    return null;
  });
}
