import { useEffect, useState } from "react";
import type { Bridge } from "../bridge/bridge";
import type { DictationSettingsView, MicrophonesView } from "../bridge/contracts.g";
import { Button, Icon, Keys } from "../design/components";
import { cx } from "../design/cx";
import { MicLevel, MicrophoneControl, microphoneLabel } from "../hub/settings/MicrophoneControl";
import { countVoice, HEARD_READINGS, SILENT_AFTER_MS } from "./flow";
import type { SetupState } from "./flow";
import type { SetupActions } from "./Setup";

/** The line the try asks for: everyday, short, and easy to check by eye. */
export const TRY_LINE = "Can we move tomorrow's meeting to three o'clock?";

interface TryStepProps {
  state: SetupState;
  actions: SetupActions;
  bridge: Bridge;
}

/**
 * Step 3 · Try it out (4.1 · 25, layout C): one thing at a time. First the mic test, big and on
 * its own, which waits until it hears a voice; then one real Dictation, typed into the box here
 * instead of pasted. Skipped model or key: the mic test only.
 */
export function TryStep({ state, actions, bridge }: TryStepProps) {
  const { view, mics } = useMicrophone(bridge);
  const done = state.tryPhase === "try" && state.tried !== null;
  return (
    <>
      <div className="setup-try">
        {state.tryPhase === "mic" ? (
          <MicTest state={state} actions={actions} bridge={bridge} view={view} mics={mics} />
        ) : (
          <Try state={state} view={view} />
        )}
      </div>
      <footer className="setup-foot">
        <Button variant="ghost" onClick={actions.back}>Back</Button>
        <span className="setup-grow" />
        {!done && <Button variant="ghost" onClick={actions.skip}>Skip</Button>}
        <Button variant="primary" disabled={state.tryPhase === "mic" && !state.heard} onClick={actions.continueFromTry}>
          Continue
        </Button>
      </footer>
    </>
  );
}

/** The chosen microphone and Windows' list, kept current as either changes. */
function useMicrophone(bridge: Bridge) {
  const [view, setView] = useState<DictationSettingsView | null>(null);
  const [mics, setMics] = useState<MicrophonesView | null>(null);
  useEffect(() => {
    let live = true;
    const offView = bridge.on("settings.dictation", ({ dictation }) => setView(dictation));
    const offMics = bridge.on("mic.devices", ({ microphones }) => setMics(microphones));
    bridge.call("settings.getDictation", {}).then((v) => live && setView(v), () => undefined);
    bridge.call("mic.list", {}).then((m) => live && setMics(m), () => undefined);
    return () => {
      live = false;
      offView();
      offMics();
    };
  }, [bridge]);
  return { view, mics };
}

interface MicTestProps extends TryStepProps {
  view: DictationSettingsView | null;
  mics: MicrophonesView | null;
}

function MicTest({ state, actions, bridge, view, mics }: MicTestProps) {
  // The bars are MicLevel's; this only counts voice until it has heard you, and offers the mic
  // list if nothing comes. actions is new each render but only dispatches, so it isn't a dependency.
  useEffect(() => {
    if (state.heard) return;
    let readings = 0;
    const off = bridge.on("mic.level", ({ level }) => {
      readings = countVoice(readings, level);
      if (readings >= HEARD_READINGS) actions.heard();
    });
    const timer = setTimeout(actions.micSilent, SILENT_AFTER_MS);
    return () => {
      off();
      clearTimeout(timer);
    };
  }, [bridge, state.heard]);

  const silent = state.silent && !state.heard;
  return (
    <>
      <span className="setup-mic-ring" aria-hidden="true">
        <MicLevel bridge={bridge} />
      </span>
      <h1 className="vc-step-title" tabIndex={-1}>Say hello</h1>
      <p className="setup-sub">So VoiceCtrl knows it can hear you.</p>
      {!silent && view && mics && <span className="setup-cap">{microphoneLabel(view, mics)}</span>}
      <div className="setup-try-status" role="status">
        {state.heard ? (
          <span className="setup-ok">
            <Icon name="check" size={16} />
            We can hear you
          </span>
        ) : silent ? (
          <span className="setup-note">
            <Icon name="alert" size={16} />
            We can't hear you. Try another microphone:
          </span>
        ) : (
          <span className="setup-cap">Listening…</span>
        )}
      </div>
      {silent && view && mics && (
        <span className="setup-try-mics">
          <MicrophoneControl
            bridge={bridge}
            view={view}
            mics={mics}
            landing={false}
            showTest={false}
            onPick={(id) => void bridge.call("settings.setMicrophone", { id }).catch(() => undefined)}
          />
        </span>
      )}
    </>
  );
}

function Try({ state, view }: { state: SetupState; view: DictationSettingsView | null }) {
  const keys = view?.triggerKey;
  return (
    <>
      {keys && <Keys keys={keys} />}
      <h1 className="setup-try-ask" tabIndex={-1}>Hold these keys, say this, then let go:</h1>
      <p className="setup-try-line">“{TRY_LINE}”</p>
      <div className={cx("setup-try-box", state.tried !== null && "is-filled")} role="status" aria-label="What VoiceCtrl typed">
        {state.tried ?? <span className="setup-try-caret" aria-hidden="true" />}
      </div>
      {state.tried !== null && (
        <span className="setup-ok">
          <Icon name="check" size={16} />
          That's it. Hold the keys in any app and it types where your cursor is.
        </span>
      )}
    </>
  );
}
