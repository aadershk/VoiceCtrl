/** How polished's line when the cleanup model runs on this PC (4.1 · 79: one model, no choice to explain). */
export const TIDIED_LINE = "Tidied by the cleanup model on this PC.";

/** The lasting line for a PC that can't clean a long Dictation in time (4.1 · 10 decision 4). */
export const LIGHTER_LONG_LINE = "The end of a long Dictation can get a lighter cleanup on this PC, so it still pastes in seconds.";

/** How polished's warning where Polished is slower than this PC suits (owner's words, 4.1 · 76). */
export const POLISHED_SLOW_LINE = "May be slow on this PC. Clean is recommended.";

/** The one-time suggestion on a PC too slow for Offline cleanup in about 4 s (4.1 · 82). */
export const SUGGEST_ONLINE_LINE = "This PC is slow at tidying words, so Online pastes faster here.";

/** A download size as "2.3 GB", to one decimal, the way Windows writes file sizes: the same measure
 * as the "2400 MB" the progress line shows beside it. */
export function gigabytes(bytes: number): string {
  return `${(bytes / 1024 ** 3).toFixed(1)} GB`;
}
