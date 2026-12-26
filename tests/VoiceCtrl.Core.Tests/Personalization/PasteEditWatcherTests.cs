using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Tests.Dictation;
using Xunit;

namespace VoiceCtrl.Core.Tests.Personalization;

public class PasteEditWatcherTests
{
    private const string Pasted = "I will send it to Adarsh tomorrow.";
    private const string Fixed = "I will send it to Aadersh tomorrow.";

    private static readonly IntPtr StartWindow = 100;
    private static readonly IntPtr OtherWindow = 200;

    private readonly FakeTimer _timer = new();
    private readonly FakeBox _box = new();
    private readonly List<(string Pasted, string Box)> _ended = [];
    private IntPtr _foreground = StartWindow;
    private bool _on = true;
    private readonly PasteEditWatcher _watcher;

    public PasteEditWatcherTests()
    {
        _watcher = new PasteEditWatcher(new FakeBoxes(() => _box), _timer, () => _foreground, () => _on, _ => false, (p, b) => _ended.Add((p, b)));
    }

    private void Type(string boxNow)
    {
        _box.Text = boxNow;
        _watcher.OnKeyTyped();
        _timer.Advance(PasteEditWatcher.ReadAfterTyping);
    }

    [Fact]
    public void A_fix_is_judged_when_the_watch_runs_out()
    {
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        Type(Fixed);

        _timer.Advance(PasteEditWatcher.WatchFor);

        Assert.Equal([(Pasted, Fixed)], _ended);
    }

    [Fact]
    public void A_fixed_chat_message_that_was_then_sent_still_counts()
    {
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        Type(Fixed);
        Type("");

        _watcher.Stop();

        Assert.Equal([(Pasted, Fixed)], _ended);
    }

    [Fact]
    public void Typing_in_another_window_ends_the_watch()
    {
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        Type(Fixed);

        _foreground = OtherWindow;
        _watcher.OnKeyTyped();

        Assert.Single(_ended);
        int reads = _box.Reads;
        _timer.Advance(PasteEditWatcher.WatchFor);
        Assert.Equal(reads, _box.Reads);
    }

    [Fact]
    public void Nothing_is_read_until_the_user_types_except_once_at_the_end()
    {
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        _timer.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, _box.Reads);

        _watcher.Stop();

        Assert.Equal(1, _box.Reads);
        Assert.Equal([(Pasted, Pasted)], _ended);
    }

    [Fact]
    public void The_next_dictation_ends_the_last_watch_before_a_new_one_starts()
    {
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        Type(Fixed);

        _watcher.Watch("Another Dictation was pasted here.");

        Assert.Equal([(Pasted, Fixed)], _ended);
    }

    [Fact]
    public void A_box_that_cant_be_read_is_not_watched()
    {
        var watcher = new PasteEditWatcher(new FakeBoxes(() => null), _timer, () => _foreground, () => true, _ => false, (p, b) => _ended.Add((p, b)));
        watcher.Watch(Pasted);
        watcher.OnKeyTyped();
        _timer.Advance(PasteEditWatcher.WatchFor);

        Assert.Empty(_ended);
    }

    [Fact]
    public void Switched_off_it_never_reads_the_box()
    {
        _on = false;
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        Type(Fixed);
        _timer.Advance(PasteEditWatcher.WatchFor);

        Assert.Equal(0, _box.Reads);
        Assert.Empty(_ended);
    }

    [Fact]
    public void Typing_restarts_the_pause_so_the_box_is_read_once_per_pause()
    {
        _box.Text = Pasted;
        _watcher.Watch(Pasted);
        for (int i = 0; i < 5; i++)
        {
            _watcher.OnKeyTyped();
            _timer.AdvanceMs(100);
        }

        Assert.Equal(0, _box.Reads);
        _timer.Advance(PasteEditWatcher.ReadAfterTyping);
        Assert.Equal(1, _box.Reads);
    }

    private sealed class FakeBox : IWatchedBox
    {
        public string? Text { get; set; }

        public int Reads { get; private set; }

        public IntPtr Window => StartWindow;

        public Task<string?> ReadAsync()
        {
            Reads++;
            return Task.FromResult(Text);
        }
    }

    private sealed class FakeBoxes(Func<IWatchedBox?> focused) : IWatchedBoxes
    {
        public Task<IWatchedBox?> FocusedAsync() => Task.FromResult(focused());
    }
}
