import { useState } from "react";
import type { ModelCheck, ModelOption, ModelRow } from "../../bridge/contracts.g";
import { Button, Menu, MenuAnchor, MenuItem, MenuSeparator } from "../../design/components";

export interface ModelControlProps {
  row: ModelRow;
  /** The newer models the provider lists for the key; read when the list opens. */
  loadNewer: () => Promise<ModelOption[]>;
  /** Picks a model; a custom one is checked first. Resolves with what the check found, or null. */
  onPick: (model: string) => Promise<ModelCheck | null>;
  /** Says what happened, as the other rows do. */
  toast: (text: string, options?: { error: true }) => void;
}

/** What a custom model's check means, in the row's words. */
export const CHECK_TEXT: Record<Exclude<ModelCheck, "works">, string> = {
  cantHearAudio: "That model can't hear audio. Pick another.",
  couldNotCheck: "Couldn't check that model. Check its name and your key.",
};

/**
 * The Model row (4.1 · 83, owner's idea): the models VoiceCtrl tested, with a month's cost, then the
 * newer ones the provider lists, marked "Not tested", then "Custom model…", which opens a field. A
 * custom model is saved only once it heard a short spoken clip.
 */
export function ModelControl({ row, loadNewer, onPick, toast }: ModelControlProps) {
  const [open, setOpen] = useState(false);
  const [newer, setNewer] = useState<ModelOption[]>([]);
  const [custom, setCustom] = useState<string | null>(null);
  const [checking, setChecking] = useState(false);
  const current = row.options.find((option) => option.id === row.picked)?.name ?? row.picked;

  const toggle = () => {
    const opening = !open;
    setOpen(opening);
    if (opening) void loadNewer().then(setNewer, () => setNewer([]));
  };

  const pick = async (model: string) => {
    if (model === row.picked) return;
    setChecking(true);
    try {
      const check = await onPick(model);
      if (check === null || check === "works") {
        setCustom(null);
        toast("Model saved.");
      } else {
        toast(CHECK_TEXT[check], { error: true });
      }
    } catch {
      toast("Couldn't save that model.", { error: true });
    } finally {
      setChecking(false);
    }
  };

  if (custom !== null) {
    return (
      <>
        <input
          className="vc-input hub-other-model"
          aria-label="Custom model"
          placeholder="The model's name"
          autoComplete="off"
          spellCheck={false}
          autoFocus
          value={custom}
          disabled={checking}
          onChange={(event) => setCustom(event.target.value)}
          onKeyDown={(event) => {
            if (event.key === "Enter" && custom.trim()) void pick(custom.trim());
            if (event.key === "Escape") setCustom(null);
          }}
        />
        <Button variant="ghost" size="sm" disabled={checking} onClick={() => setCustom(null)}>
          Cancel
        </Button>
        <Button variant="primary" size="sm" disabled={checking || custom.trim() === ""} onClick={() => void pick(custom.trim())}>
          {checking ? "Checking" : "Check and save"}
        </Button>
      </>
    );
  }

  return (
    <MenuAnchor>
      <Button
        className="hub-level-button"
        trailingIcon="chevronDown"
        aria-haspopup="menu"
        aria-expanded={open}
        aria-label={`Model: ${current}`}
        disabled={checking}
        onClick={toggle}
      >
        {current}
      </Button>
      <Menu open={open} onClose={() => setOpen(false)} label="Model" placement="below-end">
        {row.options.map((option) => (
          <MenuItem key={option.id} selected={option.id === row.picked} onSelect={() => void pick(option.id)}>
            <span className="hub-level-item">
              <b>{option.name}</b>
              <span>{option.note ?? "Custom"}</span>
            </span>
          </MenuItem>
        ))}
        {newer.length > 0 && <MenuSeparator />}
        {newer.map((option) => (
          <MenuItem key={option.id} selected={option.id === row.picked} onSelect={() => void pick(option.id)}>
            <span className="hub-level-item">
              <b>{option.name}</b>
              <span>Newer · Not tested</span>
            </span>
          </MenuItem>
        ))}
        <MenuSeparator />
        <MenuItem onSelect={() => setCustom("")}>Custom model…</MenuItem>
      </Menu>
    </MenuAnchor>
  );
}
