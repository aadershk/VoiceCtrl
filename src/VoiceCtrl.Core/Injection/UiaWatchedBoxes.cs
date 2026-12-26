using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Learned words' boxes (4.1 · 22), read through UI Automation the way <see cref="PasteLanding"/>
/// reads a paste back: the focused element's text, or an edit box's value. Password boxes and
/// terminals are never watched (a terminal's text is the program's, not the user's edit). Every
/// read runs off the calling thread and gives up after <see cref="Deadline"/>, so a hung app can't
/// stall VoiceCtrl.
/// </summary>
public sealed class UiaWatchedBoxes : IWatchedBoxes
{
    /// <summary>More text than this is a long document: only the part around the caret is read.</summary>
    internal const int MaxReadCharacters = 8000;

    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(250);

    public async Task<IWatchedBox?> FocusedAsync()
    {
        IntPtr window = NativeMethods.GetForegroundWindow();
        if (AppKinds.IsTerminal(ForegroundAppDetector.ProcessNameOf(window)))
        {
            return null;
        }

        Box? box = await RunAsync(() =>
        {
            if (WindowsScreenNames.IsPrivateWindow(window))
            {
                return null;
            }

            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null || focused.Current.IsPassword)
            {
                return null;
            }

            var candidate = new Box(window, focused);
            return candidate.Read() is null ? null : candidate;
        }).ConfigureAwait(true);
        return box;
    }

    private static async Task<T?> RunAsync<T>(Func<T?> read)
        where T : class
    {
        try
        {
            return await Task.Run(read).WaitAsync(Deadline).ConfigureAwait(true);
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
        {
            return null;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("LearnedWordsRead", ex);
            return null;
        }
    }

    private sealed class Box(IntPtr window, AutomationElement element) : IWatchedBox
    {
        public IntPtr Window => window;

        public Task<string?> ReadAsync() => RunAsync(Read);

        public string? Read()
        {
            try
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out object? textPattern) && textPattern is TextPattern text)
                {
                    string all = text.DocumentRange.GetText(MaxReadCharacters + 1);
                    if (all.Length <= MaxReadCharacters)
                    {
                        return all;
                    }

                    // A long document: the stretch around the caret, where the paste and the fix are.
                    TextPatternRange[] selection = text.GetSelection();
                    if (selection.Length == 0)
                    {
                        return null;
                    }

                    TextPatternRange around = selection[0].Clone();
                    around.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -MaxReadCharacters / 2);
                    around.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, MaxReadCharacters / 2);
                    return around.GetText(MaxReadCharacters + 1);
                }

                // Only a text box's value is its text: a browser page's Document has a ValuePattern
                // too, holding the address.
                if (element.Current.ControlType == ControlType.Edit
                    && element.TryGetCurrentPattern(ValuePattern.Pattern, out object? valuePattern) && valuePattern is ValuePattern value)
                {
                    return value.Current.Value;
                }

                return null;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or NotSupportedException or ArgumentException)
            {
                return null;
            }
        }
    }
}
