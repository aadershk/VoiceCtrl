import type { DictationStats } from "../../bridge/contracts.g";
import { statsText } from "./format";

/**
 * The stats strip (4.1 · 24, look B signed off on 2026-12-02): one quiet line under the Dictations
 * subtitle with words dictated, time saved against typing and speaking speed. The counts come from
 * the host and outlive Keep Dictations' last 50; when counting started and "Nx typing" are on hover.
 */
export function StatsStrip({ stats }: { stats: DictationStats }) {
  const text = statsText(stats);
  return (
    <p className="dict-stats" title={`Counted on this PC since ${text.since}`}>
      <b>{text.words}</b> words dictated · <b>{text.saved}</b> saved vs typing ·{" "}
      <span title={text.timesTyping ?? undefined}>
        <b>{text.wpm}</b> words a minute
      </span>
    </p>
  );
}
