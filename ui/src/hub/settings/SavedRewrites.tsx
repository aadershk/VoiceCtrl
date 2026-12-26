import { useCallback, useEffect, useId, useRef, useState } from "react";
import type { ReactNode } from "react";
import type { Bridge } from "../../bridge/bridge";
import type {
  DictationSettingsView,
  SavedRewriteEditError,
  SavedRewriteKey,
  SavedRewriteKeyCapture,
  SavedRewriteView,
} from "../../bridge/contracts.g";
import { Button, Icon, InlineEditor, Keys, TextArea, TextField } from "../../design/components";
import type { HubApi } from "../hubContext";
import { KeyControl } from "./KeyControl";

/** Core's limits (C# `SavedRewrite`). */
export const MAX_SAVED_REWRITES = 10;
export const MAX_NAME_LENGTH = 30;
export const MAX_INSTRUCTION_WORDS = 60;

const SAVE_FAILED = "Couldn't save that change. Try again.";

/** Words as Core counts them: runs of anything but whitespace. */
export function wordCount(text: string): number {
  const trimmed = text.trim();
  return trimmed.length === 0 ? 0 : trimmed.split(/\s+/).length;
}

export const keyChips = (key: SavedRewriteKey): string[] => [...key.modifiers, key.keyLabel];

type Field = "name" | "instruction" | "key";

/** The open editor: a rewrite's place in the list, or null for Add. Nothing is saved until Save rewrite. */
interface Draft {
  index: number | null;
  name: string;
  instruction: string;
  key: SavedRewriteKey | null;
  error: { field: Field; message: string } | null;
}

/** Why Save rewrite didn't save, under the field it is about, or as a toast when it's about no field. */
function saveProblem(error: Exclude<SavedRewriteEditError, "none">, name: string): { field: Field | null; message: string } {
  switch (error) {
    case "nameMissing":
      return { field: "name", message: "Give it a name." };
    case "nameTooLong":
      return { field: "name", message: `Use up to ${MAX_NAME_LENGTH} characters.` };
    case "nameTaken":
      return { field: "name", message: `There's already a rewrite called “${name}”.` };
    case "instructionMissing":
      return { field: "instruction", message: "Say how to rewrite the text." };
    case "instructionTooLong":
      return { field: "instruction", message: `Use up to ${MAX_INSTRUCTION_WORDS} words.` };
    case "keyInUse":
      return { field: "key", message: "VoiceCtrl already uses that key. Choose another." };
    case "full":
      return { field: null, message: `You have ${MAX_SAVED_REWRITES} saved rewrites, the most there can be.` };
    case "notFound":
      return { field: null, message: "That rewrite was removed meanwhile, so nothing was saved." };
  }
}

/**
 * "Change" in the editor (4.1 · 19): the host listens as it does for Paste Again, including the
 * "taken by another app" hint, but hands the chosen keys back to the editor instead of saving them.
 */
export function useSavedRewriteKeyCapture(bridge: Bridge) {
  const [capturing, setCapturing] = useState(false);
  const [hint, setHint] = useState<string | null>(null);
  const run = useRef(0);
  const listening = useRef(false);

  // Another row's capture shares the event; only this one's hints are shown here.
  useEffect(() => bridge.on("settings.captureHint", ({ message }) => listening.current && setHint(message)), [bridge]);
  useEffect(
    () => () => {
      if (listening.current) void bridge.call("settings.cancelCapture", {}).catch(() => undefined);
    },
    [bridge],
  );

  const start = useCallback(
    (index: number | null, onKey: (key: SavedRewriteKey, warning: string | null) => void) => {
      const mine = ++run.current;
      listening.current = true;
      setCapturing(true);
      setHint(null);
      const done = (result: SavedRewriteKeyCapture | null) => {
        if (mine !== run.current) return;
        listening.current = false;
        setCapturing(false);
        setHint(null);
        if (result?.key) onKey(result.key, result.warning);
      };
      bridge.call("settings.captureSavedRewriteKey", { index }).then(done, () => done(null));
    },
    [bridge],
  );

  const cancel = useCallback(() => {
    if (listening.current) void bridge.call("settings.cancelCapture", {}).catch(() => undefined);
  }, [bridge]);

  return { capturing, hint, start, cancel };
}

export interface SavedRewriteRows {
  /** The "Saved rewrites" row's Add button. */
  control: ReactNode;
  /** Stands in for the row's description while Add can't be used. */
  note: ReactNode | null;
  /** The rewrites, nested under the row, and the open editor. */
  after: ReactNode;
}

/**
 * Saved rewrites in Settings → Dictation, under the Rewrite key (4.1 · 19, mockup parts 1 and 2):
 * one nested row per rewrite with Edit, and an inline editor to add, change or remove one. The list
 * comes from `settings.dictation`, so every change shows once the host has saved it.
 */
export function useSavedRewriteRows(hub: HubApi, view: DictationSettingsView | null): SavedRewriteRows {
  const { bridge, toast } = hub;
  const [draft, setDraft] = useState<Draft | null>(null);
  const capture = useSavedRewriteKeyCapture(bridge);
  const rewrites = view?.savedRewrites ?? [];

  // The rewrite being edited went away (removed from another window): its editor goes too.
  useEffect(() => {
    if (draft?.index != null && draft.index >= rewrites.length) setDraft(null);
  }, [draft?.index, rewrites.length]);

  if (!view) return { control: null, note: null, after: null };

  const change = (patch: Partial<Draft>) => setDraft((d) => d && { ...d, ...patch });
  const close = () => {
    capture.cancel();
    setDraft(null);
  };
  const open = (next: Draft) => {
    capture.cancel();
    setDraft(next);
  };

  async function save() {
    if (!draft) return;
    const name = draft.name.trim();
    try {
      const { error } = await bridge.call("settings.saveSavedRewrite", {
        index: draft.index,
        name: draft.name,
        instruction: draft.instruction,
        key: draft.key,
      });
      if (error === "none") {
        close();
        toast(`Saved “${name}”`);
        return;
      }
      const problem = saveProblem(error, name);
      if (problem.field) {
        change({ error: { field: problem.field, message: problem.message } });
        return;
      }
      if (error === "notFound") close();
      toast(problem.message, { error: true });
    } catch {
      toast(SAVE_FAILED, { error: true });
    }
  }

  async function restore(index: number, removed: SavedRewriteView) {
    try {
      const { error } = await bridge.call("settings.restoreSavedRewrite", {
        index,
        name: removed.name,
        instruction: removed.instruction,
        key: removed.key,
      });
      if (error === "full") toast(`You have ${MAX_SAVED_REWRITES} saved rewrites now, so “${removed.name}” couldn't come back.`, { error: true });
      else if (error === "nameTaken") toast(`Another rewrite is called “${removed.name}” now, so it couldn't come back.`, { error: true });
      else if (error !== "none") toast(SAVE_FAILED, { error: true });
    } catch {
      toast(SAVE_FAILED, { error: true });
    }
  }

  async function remove(index: number) {
    const removed = rewrites[index];
    if (!removed) return;
    try {
      await bridge.call("settings.removeSavedRewrite", { index });
      close();
      toast(`Removed “${removed.name}”`, { action: { label: "Undo", onClick: () => void restore(index, removed) } });
    } catch {
      toast(SAVE_FAILED, { error: true });
    }
  }

  const full = rewrites.length >= MAX_SAVED_REWRITES;
  const editor = draft && (
    <div className="hub-saved-rewrite-editor">
      <SavedRewriteEditor
        draft={draft}
        rewriteKeyOn={view.rewriteKey !== null}
        capturing={capture.capturing}
        captureHint={capture.hint}
        onChange={change}
        onChangeKey={() =>
          capture.start(draft.index, (key, warning) => {
            setDraft((d) => d && { ...d, key, error: d.error?.field === "key" ? null : d.error });
            if (warning) toast(warning);
          })
        }
        onCancelKey={capture.cancel}
        onSave={() => void save()}
        onCancel={close}
        onRemove={draft.index !== null ? () => void remove(draft.index!) : undefined}
      />
    </div>
  );

  return {
    control: (
      <Button
        size="sm"
        icon="plus"
        aria-label="Add a rewrite"
        disabled={full}
        onClick={() => open({ index: null, name: "", instruction: "", key: null, error: null })}
      >
        Add
      </Button>
    ),
    note: full ? `${MAX_SAVED_REWRITES} is the most there can be. Remove one to add another.` : null,
    after: (
      <div className="hub-saved-rewrites" role="group" aria-label="Saved rewrites">
        {draft?.index === null && editor}
        {rewrites.map((rewrite, i) =>
          draft?.index === i ? (
            <div key={i}>{editor}</div>
          ) : (
            <SavedRewriteRow
              key={i}
              rewrite={rewrite}
              onEdit={() => open({ index: i, name: rewrite.name, instruction: rewrite.instruction, key: rewrite.key, error: null })}
            />
          ),
        )}
      </div>
    ),
  };
}

/** One line per rewrite: its name and key (4.1 · 44); the instruction opens with Edit. */
function SavedRewriteRow({ rewrite, onEdit }: { rewrite: SavedRewriteView; onEdit: () => void }) {
  const chips = rewrite.key ? keyChips(rewrite.key) : null;
  return (
    <div className="vc-setting hub-saved-rewrite">
      <div className="vc-setting-label">
        <b>{rewrite.name}</b>
        {rewrite.keyTaken && chips && (
          <span className="hub-setting-note" role="status">
            Another app is using {chips.join(" + ")}, so this key can't work. Choose other keys.
          </span>
        )}
      </div>
      <div className="vc-setting-control">
        {chips ? <Keys keys={chips} /> : <span className="vc-meta">No key</span>}
        <Button size="sm" aria-label={`Edit “${rewrite.name}”`} onClick={onEdit}>
          Edit
        </Button>
      </div>
    </div>
  );
}

interface EditorProps {
  draft: Draft;
  /** The by-name hint only makes sense while the Rewrite key exists. */
  rewriteKeyOn: boolean;
  capturing: boolean;
  captureHint: string | null;
  onChange: (patch: Partial<Draft>) => void;
  onChangeKey: () => void;
  onCancelKey: () => void;
  onSave: () => void;
  onCancel: () => void;
  onRemove: (() => void) | undefined;
}

function SavedRewriteEditor({ draft, rewriteKeyOn, capturing, captureHint, onChange, onChangeKey, onCancelKey, onSave, onCancel, onRemove }: EditorProps) {
  const keyLabel = useId();
  const error = (field: Field) => (draft.error?.field === field ? draft.error.message : undefined);
  const name = draft.name.trim();
  const keyError = error("key");
  return (
    <InlineEditor
      saveLabel="Save rewrite"
      onSave={onSave}
      onCancel={onCancel}
      leading={
        onRemove && (
          <Button variant="ghost" onClick={onRemove}>
            Remove rewrite
          </Button>
        )
      }
    >
      <div className="hub-editor-trigger">
        <TextField
          label="Name"
          value={draft.name}
          placeholder="e.g. Polish"
          autoFocus
          maxLength={MAX_NAME_LENGTH}
          error={error("name")}
          onChange={(event) => onChange({ name: event.target.value, error: null })}
        />
      </div>
      <TextArea
        label="Rewrite it to"
        rows={3}
        value={draft.instruction}
        placeholder="e.g. Make it shorter and friendlier. Keep every date and number."
        help={`${wordCount(draft.instruction)} of ${MAX_INSTRUCTION_WORDS} words`}
        error={error("instruction")}
        onChange={(event) => onChange({ instruction: event.target.value, error: null })}
        onKeyDown={(event) => {
          // Enter makes a new line here; Ctrl+Enter saves, as in any multi-line field.
          if (event.key === "Enter" && event.ctrlKey) {
            event.preventDefault();
            onSave();
          }
        }}
      />
      <div className="vc-field" role="group" aria-labelledby={keyLabel}>
        <span id={keyLabel}>Key</span>
        <div className="hub-saved-keyline">
          <KeyControl
            keys={draft.key ? keyChips(draft.key) : null}
            capturing={capturing}
            prompt="Press the keys"
            name="key"
            unsetLabel="No key"
            onChange={onChangeKey}
            onCancel={onCancelKey}
            onRemove={() => onChange({ key: null, error: null })}
          />
        </div>
        {capturing && captureHint ? (
          <span className="vc-field-help hub-saved-key-hint" role="status">
            {captureHint}
          </span>
        ) : (
          rewriteKeyOn && name.length > 0 && <span className="vc-field-help">Or hold the Rewrite keys and say “{name}”.</span>
        )}
        {keyError && (
          <span className="vc-field-error" role="alert">
            <Icon name="alert" size={16} />
            {keyError}
          </span>
        )}
      </div>
    </InlineEditor>
  );
}
