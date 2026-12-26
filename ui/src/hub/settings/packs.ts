import type { ModelDownloadStatus, OfflinePack, OfflinePackInfo, SpeechModelOffer } from "../../bridge/contracts.g";
import { downloadLine, downloadPercent, megabytes } from "../../setup/format";

/** What the Offline models row calls each pack. `none` is the English model Setup installs. */
export const PACK_NAMES: Record<OfflinePack, string> = {
  none: "English only",
  european: "European languages",
  allLanguages: "All languages",
};

/**
 * A pack's size as Windows writes file sizes. Setup's "632 MB" is the same measure, so the two
 * rows agree; the host's byte counts are the measured downloads (ticket 22).
 */
export function packSize(info: OfflinePackInfo): string {
  const mb = megabytes(info.bytes);
  return `${mb} MB`;
}

/** "25 languages", or "about 99 languages" for Whisper, which names 99 but is not exact about them. */
export function packLanguages(info: OfflinePackInfo): string {
  return info.pack === "allLanguages" ? `about ${info.languages} languages` : `${info.languages} languages`;
}

/** A menu item's text: the name and the facts a choice rests on. */
export function packMenuLabel(info: OfflinePackInfo): string {
  return [PACK_NAMES[info.pack], packLanguages(info), packSize(info), ...(info.slower ? ["slower"] : [])].join(" · ");
}

/** 4.1's model of a pack, while it downloads to replace the 4.0 model the install runs (4.1 · 35). */
export const NEW_MODEL_NAMES: Record<OfflinePack, string> = {
  none: "New English model",
  european: "New European model",
  allLanguages: "New All languages model",
};

/** What the offer says 4.1's model improves, as measured in 4.1 · 34. English: a fifth fewer word
 * errors, a little faster on every PC. Ultra: fewer errors but a little slower, so no speed claim. */
const NEW_MODEL_GAINS: Record<OfflinePack, string> = {
  none: "A newer English model makes about a fifth fewer mistakes, and it's a little faster.",
  european: "A newer European model makes fewer mistakes.",
  allLanguages: "A newer model makes fewer mistakes.",
};

/** The offer's line and its button's text, size included. */
export function speechOfferText(offer: SpeechModelOffer): { line: string; button: string } {
  const which = offer.pack === "european" ? "European" : "English";
  return { line: NEW_MODEL_GAINS[offer.pack], button: `Get the new ${which} model · ${megabytes(offer.bytes)} MB` };
}

/** The line under "Offline models" while a pack downloads: what, how far, and the time left.
 * `upgrading` is 4.1's model of the installed pack replacing 4.0's. */
export function packDownloadLine(pack: OfflinePack, download: ModelDownloadStatus, upgrading = false): string {
  return `${upgrading ? NEW_MODEL_NAMES[pack] : PACK_NAMES[pack]} · ${downloadLine(download)}`;
}

/** The bar's 0 to 1, from the same rule as the percentage beside it. */
export function packFraction(download: ModelDownloadStatus): number {
  return downloadPercent(download) / 100;
}
