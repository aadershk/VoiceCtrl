import { useState } from "react";
import type { ReactNode } from "react";
import type { TranscriptionSettingsView } from "../../bridge/contracts.g";
import { Button, Menu, MenuAnchor, MenuItem } from "../../design/components";
import { LEVELS, levelWait } from "../../setup/flow";
import type { CleanupLevel } from "../../setup/flow";
import { downloadLine } from "../../setup/format";
import { speechOfferText } from "./packs";
import { LIGHTER_LONG_LINE, POLISHED_SLOW_LINE, SUGGEST_ONLINE_LINE, TIDIED_LINE, gigabytes } from "./smartCleanup";

/** A stored level as the menu shows it. One nobody wrote (a hand-edited file) is Clean, which is
 *  what the host uses for it. */
export function levelOf(stored: string): CleanupLevel {
  return LEVELS.find((level) => level.value === stored)?.value ?? "standard";
}

/** Offline runs on this PC in this mode, so its cleanup model and the waits matter. */
export function usesThisPc(view: TranscriptionSettingsView): boolean {
  return view.mode !== "online";
}

/** The level picked would tidy on this PC, but there is no model to do it: its size is asked first. */
export function needsDownload(view: TranscriptionSettingsView, level: CleanupLevel): boolean {
  return level !== "verbatim" && usesThisPc(view) && !view.smartCleanupInstalled && !view.smartCleanupDownloading;
}

/** The size of the model this PC would download, for the line's and the confirm's buttons. */
export function downloadSize(view: TranscriptionSettingsView): string {
  return gigabytes(view.smartCleanupBytes);
}

export interface HowPolishedControlProps {
  view: TranscriptionSettingsView;
  onPick: (level: CleanupLevel) => void;
}

/**
 * How polished (4.1 · 44, owner: a dropdown like the Microphone row): the one cleanup control. The
 * menu lists the four levels with what each does and, where this PC does the tidying, its wait here,
 * in the words Setup uses.
 */
export function HowPolishedControl({ view, onPick }: HowPolishedControlProps) {
  const [open, setOpen] = useState(false);
  const value = levelOf(view.defaultCleanup);
  const current = LEVELS.find((level) => level.value === value)?.label ?? "Clean";
  const waits = usesThisPc(view);
  return (
    <MenuAnchor>
      <Button
        className="hub-level-button"
        trailingIcon="chevronDown"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-label={`How polished: ${current}`}
        onClick={() => setOpen((o) => !o)}
      >
        {current}
      </Button>
      <Menu open={open} onClose={() => setOpen(false)} label="How polished" placement="below-end">
        {LEVELS.map((level) => (
          <MenuItem key={level.value} selected={level.value === value} onSelect={() => level.value !== value && onPick(level.value)}>
            <span className="hub-level-item">
              <b>{level.label}</b>
              <span>{waits ? `${level.does} · ${levelWait(level.value, view.cleanedSeconds).toLowerCase()}` : level.does}</span>
            </span>
          </MenuItem>
        ))}
      </Menu>
    </MenuAnchor>
  );
}

export interface HowPolishedActions {
  cancelDownload(): void;
  retryDownload(): void;
  acceptSpeechOffer(): void;
  dismissSpeechOffer(): void;
  turnOn(): void;
  removeModel(): void;
  useOnline(): void;
  dismissOnlineSuggestion(): void;
}

/** A line with its buttons under it, as the 4.1 · 17 offers are laid out. */
function withActions(line: string, actions: ReactNode): ReactNode {
  return (
    <span className="hub-setting-offer">
      <span>{line}</span>
      <span className="hub-setting-offer-actions">{actions}</span>
    </span>
  );
}

/**
 * The one line under How polished (4.1 · 44). The first that applies wins: the cleanup model's
 * download, the 4.0 speech model offer, cleanup that is off where it would run, As said,
 * Online, and otherwise what tidies on this PC and why. A note is said in warning ink, since
 * something is wrong or waits on the person; a description is just information.
 */
export function howPolishedLine(view: TranscriptionSettingsView, act: HowPolishedActions): { note?: ReactNode; description?: ReactNode } {
  const download = view.smartCleanupDownload;
  if (view.smartCleanupDownloading && download !== null) {
    const cancel = (
      <Button variant="ghost" size="sm" onClick={act.cancelDownload}>
        Cancel
      </Button>
    );
    if (download.state === "failed") {
      const retry = (
        <Button size="sm" onClick={act.retryDownload}>
          Try again
        </Button>
      );
      return { note: withActions("The cleanup model's download stopped. Check your internet connection.", <>{retry}{cancel}</>) };
    }
    return { description: withActions(`Downloading the cleanup model · ${downloadLine(download)}`, cancel) };
  }

  if (view.speechModelOffer !== null) {
    // An install still running 4.0's speech model: offered 4.1's, never switched (4.1 · 35).
    const offer = speechOfferText(view.speechModelOffer);
    return {
      note: withActions(
        offer.line,
        <>
          <Button size="sm" onClick={act.acceptSpeechOffer}>
            {offer.button}
          </Button>
          <Button variant="ghost" size="sm" onClick={act.dismissSpeechOffer}>
            Not now
          </Button>
        </>,
      ),
    };
  }

  const level = levelOf(view.defaultCleanup);
  if (!usesThisPc(view)) return { description: "Online does the tidying, so every level takes about the same time." };

  if (level === "verbatim") {
    const line = "Every word stays as you said it, so no cleanup model runs.";
    if (!view.smartCleanupInstalled) return { description: line };
    return {
      description: withActions(
        line,
        <Button variant="ghost" size="sm" onClick={act.removeModel}>
          Remove the model · frees {downloadSize(view)}
        </Button>,
      ),
    };
  }

  if (!view.smartCleanup || !view.smartCleanupInstalled) {
    // A settings file with Smart cleanup off keeps it off (4.1 · 39): said here, one click to undo.
    const off = !view.smartCleanup;
    const size = view.smartCleanupInstalled ? "" : ` · ${downloadSize(view)}`;
    return {
      note: withActions(
        off ? "Cleanup is off, so Offline keeps your words as you said them." : "The cleanup model isn't downloaded, so Offline keeps your words as you said them.",
        <Button size="sm" onClick={act.turnOn}>
          {off ? "Turn on" : "Download"}
          {size}
        </Button>,
      ),
    };
  }

  // Fitted to this PC (4.1 · 82): Polished warns where it's slower than the PC suits, and a PC too
  // slow for Offline cleanup is offered Online once.
  const slow = level === "aggressive" && view.polishedSlow ? POLISHED_SLOW_LINE : null;
  if (view.suggestOnline) {
    return {
      note: withActions(
        [slow, SUGGEST_ONLINE_LINE].filter(Boolean).join(" "),
        <>
          <Button size="sm" onClick={act.useOnline}>
            Use Online
          </Button>
          <Button variant="ghost" size="sm" onClick={act.dismissOnlineSuggestion}>
            Not now
          </Button>
        </>,
      ),
    };
  }
  if (slow) return { note: slow };

  return {
    description: [TIDIED_LINE, view.smartCleanupLighterLong ? LIGHTER_LONG_LINE : null]
      .filter(Boolean)
      .join(" "),
  };
}
