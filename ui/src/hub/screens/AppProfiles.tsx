import { useEffect, useState } from "react";
import type { ReactNode } from "react";
import type { ProfileEntry, RunningApp, TranscriptionSettingsView } from "../../bridge/contracts.g";
import { POLISHED_SLOW_LINE } from "../settings/smartCleanup";
import { Button, Icon, IconButton, InlineEditor, ListRow, Menu, MenuAnchor, MenuItem, Segmented, TextField } from "../../design/components";
import { useHub } from "../hubContext";
import {
  CLEANUP_OPTIONS,
  INSTRUCTIONS_PLACEHOLDER,
  LAYOUT_OPTIONS,
  cleanupNote,
  exeName,
  kindLayout,
  layoutFields,
  layoutNote,
  layoutOf,
  profileError,
  profileSummary,
  styleNote,
  styleOptions,
} from "../profileCopy";
import type { ProfileField } from "../profileCopy";
import { KIND_LABELS } from "../styleCopy";
import { SAVE_FAILED } from "./DictionaryScreen";

/** Which app the open editor is for: `original` null for a new one. */
interface Editing {
  original: string | null;
  draft: ProfileEntry;
  error: { field: ProfileField; message: string } | null;
}

const BLANK: ProfileEntry = {
  processName: "",
  appName: "",
  tone: "",
  formatting: "none",
  cleanup: "default",
  emailLayout: false,
  instructions: "",
  style: "",
  kind: "other",
};

const sameApp = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

export interface AppProfiles {
  profiles: ProfileEntry[] | null;
  /** The editor for a new app, shown at the top of the screen; null when closed. */
  adding: ReactNode;
  /** True while this app's editor is open (its row shows the editor instead). */
  isEditing: (profile: ProfileEntry) => boolean;
  /** The app's row, or its open editor. */
  row: (profile: ProfileEntry) => ReactNode;
  openAdd: () => void;
}

/**
 * Apps set differently (a Profile, research 10), on the Style screen since 4.1 · 45: the list, the
 * editor in plain words (Style here, How polished here, Laid out as, How I write here), Remove with
 * Undo, and the editor for a new app. A new one starts as "Same as" everywhere, so saving it alone
 * changes nothing.
 */
export function useAppProfiles(): AppProfiles {
  const { bridge, toast } = useHub();
  const [profiles, setProfiles] = useState<ProfileEntry[] | null>(null);
  const [editing, setEditing] = useState<Editing | null>(null);
  const [apps, setApps] = useState<RunningApp[] | null>(null);
  const [defaultCleanup, setDefaultCleanup] = useState<string | null>(null);
  const [polishedSlow, setPolishedSlow] = useState(false);

  useEffect(() => {
    const follow = (view: TranscriptionSettingsView) => {
      setDefaultCleanup(view.defaultCleanup);
      setPolishedSlow(view.polishedSlow);
    };
    void bridge.call("profiles.list", {}).then((r) => setProfiles(r.profiles), () => undefined);
    void bridge.call("settings.getTranscription", {}).then(follow, () => undefined);
    return bridge.on("settings.transcription", (e) => follow(e.transcription));
  }, [bridge]);

  // Asked again each time the editor opens, since apps come and go.
  const open = (original: string | null, draft: ProfileEntry) => {
    setApps(null);
    void bridge.call("profiles.runningApps", {}).then((r) => setApps(r.apps), () => setApps([]));
    setEditing({ original, draft, error: null });
  };

  const save = async () => {
    if (!editing) return;
    const { draft } = editing;
    try {
      const result = await bridge.call("profiles.save", { original: editing.original, profile: draft });
      setProfiles(result.profiles);
      const error = profileError(result.error, draft.appName);
      if (error?.field) {
        setEditing({ ...editing, error: { field: error.field, message: error.message } });
        return;
      }
      if (error) {
        toast(error.message, { error: true });
        return;
      }
      setEditing(null);
      toast(`Saved ${draft.appName}`);
    } catch {
      toast(SAVE_FAILED, { error: true });
    }
  };

  const remove = async (profile: ProfileEntry) => {
    try {
      const result = await bridge.call("profiles.remove", { processName: profile.processName });
      setProfiles(result.profiles);
      setEditing(null);
      toast(`${profile.appName} follows ${KIND_LABELS[profile.kind]} again`, {
        action: {
          label: "Undo",
          onClick: () => void bridge.call("profiles.restore", { profile }).then((r) => setProfiles(r.profiles)),
        },
      });
    } catch {
      toast(SAVE_FAILED, { error: true });
    }
  };

  const editor = editing && (
    <ProfileEditor
      editing={editing}
      apps={apps}
      defaultCleanup={defaultCleanup}
      polishedSlow={polishedSlow}
      onChange={setEditing}
      onSave={() => void save()}
      onCancel={() => setEditing(null)}
      onRemove={
        editing.original === null ? null : () => void remove(profiles?.find((p) => sameApp(p.processName, editing.original ?? "")) ?? editing.draft)
      }
    />
  );

  const isEditing = (profile: ProfileEntry) => editing?.original != null && sameApp(editing.original, profile.processName);

  return {
    profiles,
    adding: editing?.original === null ? editor : null,
    isEditing,
    row: (profile) =>
      isEditing(profile) ? (
        editor
      ) : (
        <ListRow
          lead={<AppTile name={profile.appName} />}
          primary={profile.appName}
          meta={profileSummary(profile)}
          actions={<IconButton icon="edit" label={`Edit how ${profile.appName} is set`} onClick={() => open(profile.processName, profile)} />}
        />
      ),
    openAdd: () => open(null, BLANK),
  };
}

/** The app's initial on a `--tint` tile, the row's lead. */
function AppTile({ name }: { name: string }) {
  return (
    <span className="hub-app-tile" aria-hidden="true">
      {name.charAt(0).toUpperCase()}
    </span>
  );
}

function ProfileEditor({ editing, apps, defaultCleanup, polishedSlow, onChange, onSave, onCancel, onRemove }: {
  editing: Editing;
  apps: RunningApp[] | null;
  defaultCleanup: string | null;
  polishedSlow: boolean;
  onChange: (editing: Editing) => void;
  onSave: () => void;
  onCancel: () => void;
  onRemove: (() => void) | null;
}) {
  const { draft } = editing;
  const change = (fields: Partial<ProfileEntry>) => onChange({ ...editing, draft: { ...draft, ...fields }, error: null });
  const error = (field: ProfileField) => (editing.error?.field === field ? editing.error.message : undefined);
  const chosen = draft.processName.length > 0;
  const layout = layoutOf(draft);

  // A new app starts from what its kind gives it, so saving it alone changes nothing.
  const pick = (app: RunningApp) =>
    change({ processName: app.processName, appName: app.appName, kind: app.kind, ...layoutFields(kindLayout(app.kind), app.formatting) });

  return (
    <InlineEditor
      saveLabel="Save"
      onSave={onSave}
      onCancel={onCancel}
      leading={
        onRemove && (
          <Button variant="ghost" icon="delete" className="hub-danger-ghost" onClick={onRemove}>
            Remove
          </Button>
        )
      }
    >
      <AppPicker draft={draft} apps={apps} original={editing.original} error={error("app")} openAtStart={editing.original === null} onPick={pick} />
      {chosen && (
        <>
          <div className="vc-field">
            <span aria-hidden="true">Style here</span>
            <Segmented label="Style here" options={styleOptions(draft.kind)} value={draft.style} onChange={(style) => change({ style })} />
            <span className="vc-meta">{styleNote(draft.kind)}</span>
          </div>
          <div className="vc-field">
            <span aria-hidden="true">How polished here</span>
            <Segmented label="How polished here" options={CLEANUP_OPTIONS} value={draft.cleanup} onChange={(cleanup) => change({ cleanup })} />
            {draft.cleanup === "aggressive" && polishedSlow ? (
              <span className="vc-meta hub-field-warn">{POLISHED_SLOW_LINE}</span>
            ) : (
              <span className="vc-meta">{cleanupNote(defaultCleanup)}</span>
            )}
          </div>
          <div className="vc-field">
            <span aria-hidden="true">Laid out as</span>
            <Segmented label="Laid out as" options={LAYOUT_OPTIONS} value={layout} onChange={(next) => change(layoutFields(next, draft.formatting))} />
            <span className="vc-meta">{layoutNote(layout, draft.kind)}</span>
          </div>
          <TextField
            label="How I write here"
            value={draft.instructions}
            placeholder={INSTRUCTIONS_PLACEHOLDER}
            maxLength={400}
            error={error("instructions")}
            onChange={(event) => change({ instructions: event.target.value })}
          />
        </>
      )}
    </InlineEditor>
  );
}

/** The editor's top line: the app with its exe and "Change app", or "Choose an app" for a new one. */
function AppPicker({ draft, apps, original, error, openAtStart, onPick }: {
  draft: ProfileEntry;
  apps: RunningApp[] | null;
  original: string | null;
  error: string | undefined;
  openAtStart: boolean;
  onPick: (app: RunningApp) => void;
}) {
  const [open, setOpen] = useState(openAtStart);
  const chosen = draft.processName.length > 0;
  return (
    <div className="hub-app-picker">
      <div className="hub-app-picker-line">
        {chosen ? <AppTile name={draft.appName} /> : <span className="hub-app-tile hub-app-tile-empty" aria-hidden="true"><Icon name="plus" size={16} /></span>}
        <div className="vc-row-text">
          <span className="hub-app-picker-name">{chosen ? draft.appName : "Choose an app"}</span>
          <span className="vc-meta">{chosen ? `${exeName(draft.processName)} · ${KIND_LABELS[draft.kind]}` : "Pick one of the apps open now."}</span>
        </div>
        {/* Esc closes the menu only, not the whole editor around it. */}
        <span onKeyDown={(event) => event.key === "Escape" && open && event.stopPropagation()}>
          <MenuAnchor>
            <Button
              variant={chosen ? "ghost" : "secondary"}
              size="sm"
              trailingIcon="chevronDown"
              aria-haspopup="menu"
              aria-expanded={open}
              onClick={() => setOpen((o) => !o)}
            >
              {chosen ? "Change app" : "Choose app"}
            </Button>
            <Menu open={open && apps !== null} onClose={() => setOpen(false)} label="Open apps" placement="below-end">
              {apps?.length === 0 && (
                <MenuItem disabled onSelect={() => undefined}>
                  No apps are open. Open the app, then try again.
                </MenuItem>
              )}
              {apps?.map((app) => {
                const taken = app.hasProfile && !(original !== null && sameApp(original, app.processName));
                return (
                  <MenuItem key={app.processName} disabled={taken} selected={sameApp(app.processName, draft.processName)} onSelect={() => onPick(app)}>
                    {app.appName}
                    <span className="vc-meta hub-menu-meta">{taken ? "Already set differently" : KIND_LABELS[app.kind]}</span>
                  </MenuItem>
                );
              })}
            </Menu>
          </MenuAnchor>
        </span>
      </div>
      {error && (
        <p className="vc-field-error" role="alert">
          <Icon name="alert" size={16} />
          {error}
        </p>
      )}
    </div>
  );
}
