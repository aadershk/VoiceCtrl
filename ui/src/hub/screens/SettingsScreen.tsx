import { Fragment, useId, useLayoutEffect, useState } from "react";
import type { ReactNode } from "react";
import type { ThemePreference } from "../../bridge/contracts.g";
import { Icon, Segmented, SettingsRow } from "../../design/components";
import { useHub } from "../hubContext";
import { rowDomId, screenById, settingsGroups, settingsRows } from "../screens";
import type { SettingsRowInfo } from "../screens";
import { AboutCard } from "../settings/AboutCard";
import { useDictationRows } from "../settings/dictationRows";
import { useGeneralRows } from "../settings/generalRows";
import { useTranscriptionRows } from "../settings/transcriptionRows";
import { ScreenHeader } from "./ScreenHeader";

const themeOptions = [
  { value: "light", label: "Light" },
  { value: "dark", label: "Dark" },
  { value: "system", label: "System" },
] as const satisfies readonly { value: ThemePreference; label: string }[];

/**
 * Settings: one scrolling page of group headings (research 10). Every row from `settingsRows` is
 * here, so Quick Find can land on it; each Settings slice fills in its group's controls (the
 * Dictation group is `useDictationRows`). A group may also give a row a note, which stands in for
 * its description while something needs saying, and put more under the row (the Saved rewrites).
 * Rows rarely changed sit in More settings, folded at the bottom (4.1 · 44); Quick Find opens it.
 * The About card closes the page (DESIGN §12).
 */
export function SettingsScreen() {
  const { bridge, app, isLanding } = useHub();
  const { label, subtitle } = screenById("settings");
  const dictation = useDictationRows();
  const transcription = useTranscriptionRows();
  const general = useGeneralRows();
  const [moreOpen, setMoreOpen] = useState(false);
  const moreId = useId();

  const controls: Record<string, ReactNode> = {
    ...dictation.controls,
    ...transcription.controls,
    ...general.controls,
    theme: (
      <Segmented
        label="Theme"
        options={themeOptions}
        value={app.themePreference}
        onChange={(theme) => void bridge.call("app.setTheme", { theme })}
      />
    ),
  };
  const notes: Record<string, ReactNode> = {
    ...dictation.notes,
    ...transcription.notes,
    ...general.notes,
  };
  const descriptions: Record<string, ReactNode> = {
    ...dictation.descriptions,
    ...transcription.descriptions,
    ...general.descriptions,
  };

  const labels: Record<string, string> = { ...transcription.labels };
  const after: Record<string, ReactNode> = { ...dictation.after };
  const hidden = new Set(transcription.hidden ?? []);
  const standIns = transcription.standIns ?? {};
  const rows = settingsRows.filter((row) => !hidden.has(row.id));

  // A landing on a tucked row opens More settings in the same render, then scrolls to the row,
  // which wasn't on the page when the screen tried to.
  const landingTucked = rows.find((row) => row.more && isLanding(row.id))?.id ?? null;
  const moreShown = moreOpen || landingTucked !== null;
  useLayoutEffect(() => {
    if (landingTucked === null) return;
    setMoreOpen(true);
    document.getElementById(rowDomId(landingTucked))?.scrollIntoView?.({ block: "center" });
  }, [landingTucked]);

  const renderRows = (groupRows: readonly SettingsRowInfo[]) =>
    groupRows.map((row, i) => {
      // A hidden row Quick Find can still name lands here instead (the key while Mode is Offline).
      const standingIn = Object.keys(standIns).filter((id) => standIns[id] === row.id);
      return (
        <Fragment key={row.id}>
          {i > 0 && <div className="vc-sep" />}
          {standingIn.map((id) => (
            <span key={id} id={rowDomId(id)} className="hub-row-anchor" />
          ))}
          <SettingsRow
            id={rowDomId(row.id)}
            label={labels[row.id] ?? row.label}
            description={
              notes[row.id] ? (
                <span className="hub-setting-note" role="status">
                  {notes[row.id]}
                </span>
              ) : (
                descriptions[row.id] ?? row.description
              )
            }
            flash={isLanding(row.id) || standingIn.some(isLanding)}
          >
            {controls[row.id] ?? null}
          </SettingsRow>
          {after[row.id]}
        </Fragment>
      );
    });

  const groupsOf = (more: boolean, Heading: "h2" | "h3") =>
    settingsGroups.map((group) => {
      const groupRows = rows.filter((row) => row.group === group && (row.more ?? false) === more);
      if (groupRows.length === 0) return null;
      return (
        <section key={group} className="hub-group" aria-label={more ? `More settings: ${group}` : group}>
          <Heading className="vc-group">{group}</Heading>
          {renderRows(groupRows)}
        </section>
      );
    });

  return (
    <div className="hub-screen">
      <ScreenHeader title={label} subtitle={subtitle} />
      {groupsOf(false, "h2")}
      <section className="hub-more" aria-label="More settings">
        <button
          type="button"
          className="hub-more-toggle"
          aria-expanded={moreShown}
          aria-controls={moreId}
          onClick={() => setMoreOpen(!moreShown)}
        >
          <span className="vc-setting-label">
            <b>More settings</b>
            <span>The bar, Press Enter, Spoken symbols, Sound Cues, updates and more</span>
          </span>
          <Icon name={moreShown ? "chevronUp" : "chevronDown"} size={18} />
        </button>
        {moreShown && (
          <div id={moreId} className="hub-more-body">
            {groupsOf(true, "h3")}
          </div>
        )}
      </section>
      <AboutCard version={app.version} />
    </div>
  );
}
