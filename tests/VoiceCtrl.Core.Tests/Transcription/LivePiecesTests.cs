using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public class LivePiecesTests
{
    private const int Rate = 16000;

    /// <summary>The rules these tests describe; the app's tuned values are checked on their own.</summary>
    private static readonly CutRules Rules = new(
        TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(0.6), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(24));

    private static float[] Talk(double seconds) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(i => 0.1f * (float)Math.Sin(i * 0.1)).ToArray();

    private static float[] Pause(double seconds) => new float[(int)(seconds * Rate)];

    /// <summary>Feeds the clip in 10 ms buffers, as the recorder does.</summary>
    private static void FeedAll(LivePieces pieces, float[] clip)
    {
        for (int start = 0; start < clip.Length; start += 160)
        {
            pieces.Feed(clip.AsSpan(start, Math.Min(160, clip.Length - start)));
        }
    }

    [Fact]
    public async Task APieceFinishedWhileTalking_IsDecodedBeforeTheRelease()
    {
        var firstDecoded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var pieces = new LivePieces(
            (samples, _) => Task.FromResult($"{samples.Length / Rate} s"),
            Rules,
            pieceDone: (index, text) => { if (index == 0) firstDecoded.TrySetResult(text); });

        FeedAll(pieces, [.. Talk(12), .. Pause(0.8), .. Talk(3)]);

        // Still "talking": the first piece is already text.
        Assert.Equal("12 s", await firstDecoded.Task.WaitAsync(TimeSpan.FromSeconds(10)));

        IReadOnlyList<string>? texts = await pieces.FinishAsync(CancellationToken.None);
        Assert.Equal(["12 s", "3 s"], texts);
        Assert.Equal((12 + 0.8 + 3) * Rate, pieces.Heard, precision: 0);
    }

    [Fact]
    public async Task AShortDictation_IsOnePiece_DecodedAtTheRelease()
    {
        int decodes = 0;
        using var pieces = new LivePieces(
            (samples, _) => { Interlocked.Increment(ref decodes); return Task.FromResult("all of it"); }, Rules);

        FeedAll(pieces, Talk(5));
        Assert.Equal(0, decodes);

        Assert.Equal(["all of it"], await pieces.FinishAsync(CancellationToken.None));
    }

    [Fact]
    public async Task APieceThatFailsToDecode_MakesTheWholeResultUntrusted()
    {
        int call = 0;
        using var pieces = new LivePieces(
            (_, _) => Interlocked.Increment(ref call) == 1 ? throw new InvalidOperationException("boom") : Task.FromResult("text"),
            Rules);

        FeedAll(pieces, [.. Talk(12), .. Pause(0.8), .. Talk(3)]);

        Assert.Null(await pieces.FinishAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ThePauseBeforeTheRelease_IsNotDecoded()
    {
        int decodes = 0;
        using var pieces = new LivePieces(
            (_, _) => { Interlocked.Increment(ref decodes); return Task.FromResult("words"); }, Rules);

        FeedAll(pieces, [.. Talk(12), .. Pause(1.5)]);

        Assert.Equal(["words", ""], await pieces.FinishAsync(CancellationToken.None));
        Assert.Equal(1, decodes);
    }

    [Fact]
    public async Task ARecordingThatWasNeverCut_IsDecodedWhateverItHolds()
    {
        using var pieces = new LivePieces((_, _) => Task.FromResult("heard"), Rules);

        FeedAll(pieces, Pause(2));

        Assert.Equal(["heard"], await pieces.FinishAsync(CancellationToken.None));
    }

    [Fact]
    public async Task NothingHeard_GivesNoPieces()
    {
        using var pieces = new LivePieces((_, _) => Task.FromResult("text"), Rules);

        Assert.Empty((await pieces.FinishAsync(CancellationToken.None))!);
        Assert.Equal(0, pieces.Heard);
    }

    [Fact]
    public async Task OnceDisposed_NothingMoreIsDecoded_AndFeedingDoesNothing()
    {
        int decodes = 0;
        var pieces = new LivePieces(
            (_, _) => { Interlocked.Increment(ref decodes); return Task.FromResult("text"); }, Rules);

        pieces.Dispose();
        FeedAll(pieces, [.. Talk(12), .. Pause(0.8), .. Talk(3)]);
        await Task.Delay(200);

        Assert.Equal(0, decodes);
        Assert.Equal(0, pieces.Heard);
    }

    [Fact]
    public async Task FeedingAfterTheRelease_IsIgnored()
    {
        using var pieces = new LivePieces((samples, _) => Task.FromResult($"{samples.Length}"), Rules);
        FeedAll(pieces, Talk(2));

        IReadOnlyList<string>? texts = await pieces.FinishAsync(CancellationToken.None);
        FeedAll(pieces, Talk(2));

        Assert.Equal([$"{2 * Rate}"], texts);
        Assert.Equal(2 * Rate, pieces.Heard);
    }
}
