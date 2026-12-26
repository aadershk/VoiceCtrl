import { useEffect, useState } from "react";
import type { ReactNode } from "react";
import type { AppKind, ProfileEntry, RunningApp, Style, StyleApp, StyleGroup, StyleView } from "../../bridge/contracts.g";
import { Button, Menu, MenuAnchor, MenuItem, Segmented } from "../../design/components";
import { cx } from "../../design/cx";
import { useHub } from "../hubContext";
import { rowDomId, screenById } from "../screens";
import { KIND_LABELS, KIND_NOTES, MOVE_APPS_ROW, SET_APART_ROW, STYLE_NOTES, STYLE_OPTIONS } from "../styleCopy";
import { useAppProfiles } from "./AppProfiles";
import { SAVE_FAILED } from "./DictionaryScreen";
import { ScreenHeader } from "./ScreenHeader";

const KINDS: readonly AppKind[] = ["personalChat", "workChat", "email", "document", "other", "aiPrompt"];

/**
 * Style (ticket 56): how a Transcription reads in each kind of app. One card per kind with its Style,
 * a live example in that Style (Core writes it, exactly as a Dictation would read), and the apps on
 * that card, each of which can be moved to another kind. AI tools and code have no Style. One app
 * can also be set differently (a Profile; 4.1 · 45, owner's look A): its own Style, How polished,
 * layout and note, shown in its kind's card. "Set an app differently" adds one at the top.
 */
export function StyleScreen() {
  const { bridge, toast, isLanding } = useHub();
  const { label, subtitle } = screenById("style");
  const [view, setView] = useState<StyleView | null>(null);
  const apart = useAppProfiles();

  useEffect(() => {
    void bridge.call("style.get", {}).then(setView, () => undefined);
  }, [bridge]);

  const apply = async (call: () => Promise<StyleView>, done?: string) => {
    try {
      setView(await call());
      if (done) toast(done);
    } catch {
      toast(SAVE_FAILED, { error: true });
    }
  };

  const setStyle = (kind: AppKind, style: Style) => {
    // Shown at once; the host's answer follows.
    setView((v) => v && { ...v, groups: v.groups.map((g) => (g.kind === kind ? { ...g, style } : g)) });
    void apply(() => bridge.call("style.set", { kind, style }));
  };

  const move = (app: StyleApp | RunningApp, kind: AppKind) => {
    const id = "id" in app ? app.id : app.processName;
    const name = "id" in app ? app.name : app.appName;
    void apply(() => bridge.call("style.moveApp", { app: id, kind }), `Moved ${name} to ${KIND_LABELS[kind]}`);
  };

  const setApartButton = (
    <span id={rowDomId(SET_APART_ROW)} className={cx("hub-landing", isLanding(SET_APART_ROW) && "hub-landing-flash")}>
      <Button icon="plus" onClick={apart.openAdd}>
        Set an app differently
      </Button>
    </span>
  );
  const ofKind = (kind: AppKind) => apart.profiles?.filter((p) => p.kind === kind) ?? [];

  return (
    <div className="hub-screen">
      <ScreenHeader title={label} subtitle={subtitle} actions={setApartButton} />
      {apart.adding}
      {view && (
        <>
          <div className="hub-style-cards">
            {view.groups.map((group, i) => (
              <StyleCard
                key={group.kind}
                group={group}
                landingRow={i === 0 ? MOVE_APPS_ROW : undefined}
                landing={i === 0 && isLanding(MOVE_APPS_ROW)}
                onStyle={(style) => setStyle(group.kind, style)}
                onMove={move}
                setApart={ofKind(group.kind)}
                wide={ofKind(group.kind).some(apart.isEditing)}
                renderRow={apart.row}
              />
            ))}
          </div>
        </>
      )}
    </div>
  );
}

function StyleCard({ group, landingRow, landing, onStyle, onMove, setApart, wide, renderRow }: {
  group: StyleGroup;
  landingRow: string | undefined;
  landing: boolean;
  onStyle: (style: Style) => void;
  onMove: (app: StyleApp | RunningApp, kind: AppKind) => void;
  /** The apps of this kind set differently, shown under its apps. */
  setApart: readonly ProfileEntry[];
  /** True while one of them is being edited: the card takes the whole row. */
  wide: boolean;
  renderRow: (profile: ProfileEntry) => ReactNode;
}) {
  const example = group.examples.find((e) => e.style === group.style) ?? group.examples[0];
  const titleId = `style-${group.kind}`;
  return (
    <section className={cx("hub-style-card", group.style === null && "hub-style-card-plain", wide && "hub-style-card-wide")} aria-labelledby={titleId}>
      <div className="hub-style-head">
        <h2 id={titleId} className="hub-style-title">{KIND_LABELS[group.kind]}</h2>
        <span className="vc-meta">{KIND_NOTES[group.kind]}</span>
      </div>
      {group.style !== null && (
        <div className="hub-style-choice">
          <Segmented label={`${KIND_LABELS[group.kind]} style`} options={STYLE_OPTIONS} value={group.style} onChange={onStyle} />
          <span className="vc-meta">{STYLE_NOTES[group.style]}</span>
        </div>
      )}
      <figure className="hub-style-example">
        <figcaption>Example</figcaption>
        <p>{example?.text}</p>
      </figure>
      <div id={landingRow && rowDomId(landingRow)} className={cx("hub-style-apps", landing && "hub-landing-flash")}>
        {group.apps.map((app) => (
          <AppChip key={app.id} app={app} kind={group.kind} onMove={onMove} />
        ))}
        <AddApp kind={group.kind} onMove={onMove} />
      </div>
      {setApart.length > 0 && (
        <div className="hub-style-apart">
          <span className="hub-style-apart-label">Set differently</span>
          {setApart.map((profile, i) => (
            <div key={profile.processName}>
              {renderRow(profile)}
              {i < setApart.length - 1 && <div className="vc-sep" />}
            </div>
          ))}
        </div>
      )}
    </section>
  );
}

/** An app on a card. Clicking it offers the other kinds to move it to. */
function AppChip({ app, kind, onMove }: { app: StyleApp; kind: AppKind; onMove: (app: StyleApp, kind: AppKind) => void }) {
  const [open, setOpen] = useState(false);
  return (
    <span onKeyDown={(event) => event.key === "Escape" && open && event.stopPropagation()}>
      <MenuAnchor>
        <button
          type="button"
          className={cx("hub-style-app", app.moved && "hub-style-app-moved")}
          aria-haspopup="menu"
          aria-expanded={open}
          aria-label={`${app.name}: move to another kind of app`}
          onClick={() => setOpen((o) => !o)}
        >
          {app.name}
        </button>
        <Menu open={open} onClose={() => setOpen(false)} label={`Move ${app.name} to`} placement="below-start">
          {KINDS.map((target) => (
            <MenuItem key={target} selected={target === kind} onSelect={() => target !== kind && onMove(app, target)}>
              {KIND_LABELS[target]}
            </MenuItem>
          ))}
        </Menu>
      </MenuAnchor>
    </span>
  );
}

/** "Add app": one of the apps open now, moved onto this card. */
function AddApp({ kind, onMove }: { kind: AppKind; onMove: (app: RunningApp, kind: AppKind) => void }) {
  const { bridge } = useHub();
  const [open, setOpen] = useState(false);
  const [apps, setApps] = useState<RunningApp[] | null>(null);

  const toggle = () => {
    if (!open) {
      setApps(null);
      void bridge.call("profiles.runningApps", {}).then((r) => setApps(r.apps), () => setApps([]));
    }
    setOpen((o) => !o);
  };

  const elsewhere = apps?.filter((app) => app.kind !== kind) ?? [];
  return (
    <span onKeyDown={(event) => event.key === "Escape" && open && event.stopPropagation()}>
      <MenuAnchor>
        <Button variant="ghost" size="sm" icon="plus" aria-haspopup="menu" aria-expanded={open} onClick={toggle}>
          Add app
        </Button>
        <Menu open={open && apps !== null} onClose={() => setOpen(false)} label={`Add an open app to ${KIND_LABELS[kind]}`} placement="below-start">
          {elsewhere.length === 0 && (
            <MenuItem disabled onSelect={() => undefined}>
              No other apps are open. Open the app, then try again.
            </MenuItem>
          )}
          {elsewhere.map((app) => (
            <MenuItem key={app.processName} onSelect={() => onMove(app, kind)}>
              {app.appName}
              <span className="vc-meta hub-menu-meta">{KIND_LABELS[app.kind]}</span>
            </MenuItem>
          ))}
        </Menu>
      </MenuAnchor>
    </span>
  );
}
