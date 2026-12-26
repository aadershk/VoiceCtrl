import { useLayoutEffect, useMemo, useRef } from "react";
import type { DictationItem } from "../../bridge/contracts.g";
import { Button } from "../../design/components";
import { popoverEnter } from "../../design/motion";
import { changeSummary, wordDiff } from "./wordDiff";
import type { DiffPart } from "./wordDiff";

/** Whose changes the card shows: a Saved rewrite by name, a rewrite by voice, or Smart cleanup. */
export function changesTitle(item: DictationItem): string {
  if (item.rewriteName) return `What ${item.rewriteName} changed`;
  return item.isRewrite ? "What the rewrite changed" : "What Smart cleanup changed";
}

function Words({ parts }: { parts: DiffPart[] }) {
  return (
    <p>
      {parts.map((part, i) =>
        part.mark === "cut" ? <del key={i}>{part.text}</del> : part.mark === "new" ? <ins key={i}>{part.text}</ins> : part.text,
      )}
    </p>
  );
}

export interface ChangesCardProps {
  item: DictationItem;
  /** The element id a landing scrolls to (`hub.show("dictations", <id>)` from the pill). */
  id: string;
  onRestore: () => void;
}

/**
 * "See what changed" (4.1 · 19, mockup part 4): the Dictation before and after side by side, the
 * cut words struck through and the new ones marked, with Restore original to undo it here.
 */
export function ChangesCard({ item, id, onRestore }: ChangesCardProps) {
  const ref = useRef<HTMLElement>(null);
  const diff = useMemo(() => wordDiff(item.original ?? "", item.text), [item.original, item.text]);
  const title = changesTitle(item);

  useLayoutEffect(() => {
    if (ref.current) popoverEnter(ref.current, "top center");
  }, []);

  return (
    <section ref={ref} id={id} className="vc-card dict-changes" aria-label={title}>
      <div className="dict-changes-head">
        <b>{title}</b>
        <span className="vc-meta">{changeSummary(diff)}</span>
        <span className="dict-changes-spacer" />
        <Button icon="retry" onClick={onRestore}>
          Restore original
        </Button>
      </div>
      <div className="dict-changes-cols">
        <div>
          <span className="dict-changes-label">Before</span>
          <Words parts={diff.before} />
        </div>
        <div>
          <span className="dict-changes-label">After</span>
          <Words parts={diff.after} />
        </div>
      </div>
    </section>
  );
}
