using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Interop;

namespace VoiceCtrl.Input;

internal sealed partial class KeyboardHook
{
    /// <summary>One held key set (the Trigger Key, or the Rewrite key): its tracker, its hold
    /// timer and the typed key of a combination. The timer callback is kept here so native code
    /// never holds a collected delegate.</summary>
    private sealed class HoldBinding
    {
        public HoldBinding(TriggerKeyTracker tracker, int typedVk, Win32.TimerProc timerProc, bool deferShortcutBreak, uint holdThresholdMs, bool usesWinKey)
        {
            HoldThresholdMs = holdThresholdMs;
            UsesWinKey = usesWinKey;
            Tracker = tracker;
            TypedVk = typedVk;
            TimerProc = timerProc;
            DeferShortcutBreak = deferShortcutBreak;
        }

        public TriggerKeyTracker Tracker { get; }

        /// <summary>Every key of the set.</summary>
        public IReadOnlyList<int> Keys { get; init; } = [];

        /// <summary>How long the keys must stay down before the hold starts; 0 starts it at the press.</summary>
        public uint HoldThresholdMs { get; }

        public bool UsesWinKey { get; }

        /// <summary>True from the hold's start until it ends or is cancelled.</summary>
        public bool HoldActive { get; set; }

        /// <summary>The combination's one non-modifier key (e.g. the Space of Ctrl+Space), or 0.
        /// While the combination is held it is swallowed, so it never types into the focused app.</summary>
        public int TypedVk { get; }

        public Win32.TimerProc TimerProc { get; }

        /// <summary>True when Windows is kept from acting on the held keys only once the hold begins,
        /// not as soon as they are down.</summary>
        public bool DeferShortcutBreak { get; }

        public bool TypedDownSwallowed { get; set; }

        public UIntPtr Timer { get; set; }

        public bool IsModifierOnlyCombination => TypedVk == 0 && Tracker.IsMultiKey;

        /// <summary>Windows would act on these keys when they come up (Start menu, menu bar).</summary>
        public bool NeedsBreak => TypedVk != 0 || IsModifierOnlyCombination || UsesWinKey;
    }
}
