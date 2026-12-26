import { useCallback, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import type { OfflinePack, TranscriptionModePreference } from "../../bridge/contracts.g";
import { Segmented } from "../../design/components";
import type { CleanupLevel } from "../../setup/flow";
import { useHub } from "../hubContext";
import type { GroupRows } from "./dictationRows";
import { ApiKeyControl } from "./ApiKeyControl";
import type { KeyEdit } from "./ApiKeyControl";
import { OfflineModelsControl } from "./OfflineModelsControl";
import { ModelControl } from "./ModelControl";
import { OtherProviderControl } from "./OtherProviderControl";
import { KEY_HINTS, PROVIDERS, PROVIDER_NAMES, keyName } from "./providers";
import { HowPolishedControl, downloadSize, howPolishedLine, needsDownload } from "./HowPolished";
import { NEW_MODEL_NAMES, PACK_NAMES, packDownloadLine, packLanguages } from "./packs";
import { useTranscriptionSettings } from "./useTranscriptionSettings";

const modeOptions = [
  { value: "auto", label: "Auto" },
  { value: "online", label: "Online" },
  { value: "offline", label: "Offline" },
] as const satisfies readonly { value: TranscriptionModePreference; label: string }[];

/**
 * The Online and Offline group (slice 22): Mode, the Online provider and its key (ticket 60: Gemini,
 * NVIDIA, OpenAI or Other, with Other's address and model), shown only where Online can run (4.1 · 44),
 * How polished, the one cleanup control (4.1 · 44), and Offline models.
 * Every change is saved by the host and applies to the next Dictation; the rows follow
 * `settings.transcription`. The key's typing state lives here, because what it says (checking, or
 * that the key didn't work) replaces the row's description.
 */
export function useTranscriptionRows(): GroupRows {
  const { bridge, isLanding, toast, confirm } = useHub();
  const view = useTranscriptionSettings(bridge);
  const [edit, setEdit] = useState<KeyEdit | null>(null);
  const previous = useRef(view);

  // A download finishing is worth saying: it ran in the background of whatever they were doing. One
  // effect for both rows, since each needs the view from before this change.
  useEffect(() => {
    const before = previous.current;
    previous.current = view;
    if (!view || !before) return;
    if (before.downloadingPack !== null && view.downloadingPack === null) {
      if (before.downloadingPack !== before.installedPack) {
        if (view.installedPack === before.downloadingPack) toast(`${PACK_NAMES[view.installedPack]} installed. Offline now uses it.`);
      } else if (view.speechModelOffer === null) {
        // 4.1's model replaced 4.0's (4.1 · 35); after a Cancel the offer is back instead.
        toast(`${NEW_MODEL_NAMES[view.installedPack]} installed. Offline now uses it.`);
      }
    }
    if (before.smartCleanupDownloading && !view.smartCleanupDownloading && view.smartCleanupInstalled && !view.smartCleanupRetired) {
      toast("The cleanup model is ready. Offline now tidies your words.");
    }
  }, [view, toast]);

  const landingOnKey = isLanding("api-key");
  const keyState = view?.keyState;
  useEffect(() => {
    // "Add an API key" (the Overlay) and the status card's fix both land here to fix the key.
    if (landingOnKey && (keyState === "none" || keyState === "rejected")) setEdit({ text: "", phase: "editing" });
  }, [landingOnKey, keyState]);

  const save = useCallback(async () => {
    if (!edit || edit.phase === "checking") return;
    const text = edit.text.trim();
    setEdit({ text, phase: "checking" });
    try {
      const { check } = await bridge.call("settings.saveOnlineKey", { key: text });
      if (check === "didNotWork") {
        setEdit({ text, phase: "didNotWork" });
        return;
      }
      setEdit(null);
      toast(check === "works" ? "Key saved. It works." : "Key saved. There's no internet to check it, so it's checked on your next Dictation.");
    } catch {
      setEdit({ text, phase: "editing" });
      toast("Couldn't save the key. Try again.", { error: true });
    }
  }, [bridge, edit, toast]);

  const removeModel = useCallback(async () => {
    const confirmed = await confirm({
      title: "Remove the cleanup model?",
      body: "It's deleted from this PC. As said needs no model; picking another level downloads it again.",
      confirmLabel: "Remove",
    });
    if (confirmed) {
      await bridge.call("settings.removeSmartCleanup", {});
      toast("Cleanup model removed");
    }
  }, [bridge, confirm, toast]);

  // A level that tidies on this PC, with no model to do it, says the download's size first (4.1 · 44).
  const pickLevel = useCallback(
    async (level: CleanupLevel) => {
      if (!view) return;
      const download = needsDownload(view, level);
      if (download) {
        const size = downloadSize(view);
        const confirmed = await confirm({
          title: "Download the cleanup model?",
          body: `Light, Clean and Polished tidy your words with a model that runs on this PC. It's a one-time download of ${size}, and Offline keeps your words as you said them until it's done.`,
          confirmLabel: `Download · ${size}`,
          danger: false,
        });
        if (!confirmed) return;
      }
      await bridge.call("settings.setDefaultCleanup", { level, download });
    },
    [bridge, confirm, view],
  );

  const providerName = view ? PROVIDER_NAMES[view.provider] : "";
  const remove = useCallback(async () => {
    const confirmed = await confirm({
      title: `Remove the ${providerName} key?`,
      body: "Online uses your other saved keys, or stops working until you add a key again. Auto and Offline keep working.",
      confirmLabel: "Remove key",
    });
    if (confirmed) {
      await bridge.call("settings.removeOnlineKey", {});
      toast("Key removed");
    }
  }, [bridge, confirm, toast, providerName]);

  const saveOther = useCallback(
    async (baseUrl: string, model: string) => {
      try {
        const { check } = await bridge.call("settings.setOtherProvider", { baseUrl, model, textModel: "" });
        toast(check === "didNotWork" ? "Saved, but your key didn't work with it." : "Address and model saved.", check === "didNotWork" ? { error: true } : undefined);
      } catch {
        toast("Couldn't save that. The address must start with https://", { error: true });
      }
    },
    [bridge, toast],
  );

  if (!view) return { controls: {}, notes: {}, descriptions: {} };

  const controls: Record<string, ReactNode> = {
    mode: (
      <Segmented
        label="Mode"
        options={modeOptions}
        value={view.mode}
        onChange={(mode) => void bridge.call("settings.setMode", { mode })}
      />
    ),
    "online-provider": (
      <Segmented
        label="Online provider"
        options={PROVIDERS}
        value={view.provider}
        onChange={(provider) => {
          setEdit(null);
          void bridge.call("settings.setProvider", { provider });
        }}
      />
    ),
    "other-provider": <OtherProviderControl other={view.other} onSave={saveOther} />,
    "api-key": (
      <ApiKeyControl
        name={keyName(view.provider)}
        placeholder={KEY_HINTS[view.provider]}
        state={view.keyState}
        mask={view.keyMask}
        edit={edit}
        onStart={() => setEdit({ text: "", phase: "editing" })}
        onChange={(text) => setEdit((e) => (e ? { text, phase: "editing" } : e))}
        onSave={() => void save()}
        onCancel={() => setEdit(null)}
        onRemove={() => void remove()}
      />
    ),
    "online-model": view.model ? (
      <ModelControl
        row={view.model}
        loadNewer={async () => (await bridge.call("settings.newerModels", {})).models}
        onPick={async (model) => (await bridge.call("settings.pickModel", { model })).check}
        toast={toast}
      />
    ) : null,
    "default-cleanup": <HowPolishedControl view={view} onPick={(level) => void pickLevel(level)} />,
    "offline-models": (
      <OfflineModelsControl
        view={view}
        landing={isLanding("offline-models")}
        onPick={(pack: OfflinePack) => void bridge.call("settings.pickOfflinePack", { pack })}
        onUpgrade={() => void bridge.call("settings.acceptSpeechModelOffer", {})}
        onCancel={() => void bridge.call("settings.cancelOfflinePack", {})}
      />
    ),
  };

  const notes: Record<string, ReactNode> = {};
  const descriptions: Record<string, ReactNode> = {};
  const labels: Record<string, string> = { "api-key": keyName(view.provider) };
  // Offline never uses a provider or a key, so their rows go; Quick Find lands on Mode for them.
  const offline = view.mode === "offline";
  const hidden = offline
    ? ["online-provider", "api-key", "other-provider", "online-model"]
    : view.provider === "other" || !view.model ? ["online-model"] : ["other-provider"];
  const standIns: Record<string, string> = offline ? { "online-provider": "mode", "api-key": "mode", "online-model": "mode" } : {};

  // The Mode and the provider rows name the chosen provider (ticket 60).
  descriptions.mode = `Auto uses Online (${providerName}) when you are connected and Offline when you are not.`;
  // OpenAI and Other cost more, so a fallback uses them only once the person said yes (4.1 · 83).
  const backups = view.savedKeys
    .filter((p) => p !== view.provider && (view.pricierFallback === true || (p !== "openAi" && p !== "other")))
    .map((p) => PROVIDER_NAMES[p]);
  descriptions["online-provider"] =
    `Online sends your audio and text only to ${providerName}. ` +
    (backups.length > 0
      ? `If it is busy, VoiceCtrl tries your ${backups.join(" and ")} key, then Offline.`
      : "If it is busy, VoiceCtrl tries your other saved keys, then Offline.");

  // A paid key with a small prepaid balance can't run up a bill (4.1 · 83).
  if (view.provider === "gemini") {
    descriptions["api-key"] = "Stored on this PC only. Add $5 of prepaid credit in AI Studio: at $0 the key stops, so there's no surprise bill.";
  }

  if (view.provider === "other" && (view.other.baseUrl === "" || view.other.model === "")) {
    notes["other-provider"] = "Add the address and the model, then your key.";
  }

  if (view.mode === "online" && view.keyState === "none" && backups.length === 0) {
    notes.mode = `Online needs ${/^[AEIOU]/.test(providerName) ? "an" : "a"} ${keyName(view.provider)}. Add one below.`;
  }

  if (edit?.phase === "didNotWork") {
    notes["api-key"] = "That key didn't work · Try another";
  } else if (!edit && view.keyState === "rejected") {
    notes["api-key"] = "That key didn't work · Try another";
  }

  const line = howPolishedLine(view, {
    cancelDownload: () => void bridge.call("settings.cancelSmartCleanup", {}),
    retryDownload: () => void bridge.call("settings.retrySmartCleanup", {}),
    acceptSpeechOffer: () => void bridge.call("settings.acceptSpeechModelOffer", {}),
    dismissSpeechOffer: () => void bridge.call("settings.dismissSpeechModelOffer", {}),
    // With no key, Online would fail every Dictation: Auto stays Offline until the key box is filled.
    useOnline: () => {
      const hasKey = view.savedKeys.length > 0;
      void bridge.call("settings.setMode", { mode: hasKey ? "online" : "auto" });
      if (!hasKey) setEdit({ text: "", phase: "editing" });
    },
    dismissOnlineSuggestion: () => void bridge.call("settings.dismissOnlineSuggestion", {}),
    turnOn: () => void bridge.call("settings.setSmartCleanup", { on: true }),
    removeModel: () => void removeModel(),
  });
  if (line.note) notes["default-cleanup"] = line.note;
  if (line.description) descriptions["default-cleanup"] = line.description;

  if (view.downloadingPack !== null && view.download !== null) {
    if (view.download.state === "failed") {
      notes["offline-models"] = "The download stopped. Check your internet connection, then try again.";
    } else {
      descriptions["offline-models"] = packDownloadLine(view.downloadingPack, view.download, view.downloadingPack === view.installedPack);
    }
  } else if (view.installedPack !== "none") {
    const info = view.packs.find((p) => p.pack === view.installedPack);
    descriptions["offline-models"] = `${PACK_NAMES[view.installedPack]} installed${info ? ` · ${packLanguages(info)}` : ""}. Picking another pack replaces it.`;
  }

  return { controls, notes, descriptions, labels, hidden, standIns };
}
