using System.Text.Json;
using VoiceCtrl.Core.Bridge;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Bridge;

public class DictationsContractsTests
{
    [Fact]
    public void View_CarriesTimesAsUnixMilliseconds_AndAudioAsWholeSecondsOfAtLeastOne()
    {
        var at = new DateTimeOffset(2026, 9, 29, 9, 41, 0, TimeSpan.Zero);
        var record = new DictationRecord { Text = "hi", TimestampUtc = at.UtcDateTime, AppName = "Slack" };
        var failed = new FailedDictation(Guid.NewGuid(), [], TimeSpan.FromMilliseconds(300), FailureReason.NoInternet, at, null);

        DictationsView view = DictationsView.From(KeepDictations.Last50, [record], [failed], canRetryOffline: true, ["Ctrl", "Shift", "V"], totals: null);

        Assert.Equal(at.ToUnixTimeMilliseconds(), view.Dictations[0].AtMs);
        Assert.Equal("Slack", view.Dictations[0].App);
        Assert.Equal(1, view.Failed[0].AudioSeconds);
        Assert.Equal(at.ToUnixTimeMilliseconds(), view.Failed[0].AtMs);
    }

    [Fact]
    public void View_TravelsAsCamelCase()
    {
        DictationsView view = DictationsView.From(KeepDictations.Last24Hours, [], [], false, ["Ctrl", "Shift", "V"], totals: null);

        string json = JsonSerializer.Serialize(view, BridgeJsonContext.Default.DictationsView);

        Assert.Contains("\"keep\":\"last24Hours\"", json);
        Assert.Contains("\"pasteAgainKeys\":[\"Ctrl\",\"Shift\",\"V\"]", json);
    }

    [Fact]
    public void Stats_TravelAsCountsAndAUnixStart_OrNullWhenNothingIsCounted()
    {
        var since = new DateTimeOffset(2026, 10, 21, 8, 0, 0, TimeSpan.Zero);
        var totals = new DictationTotals(Words: 12_480, SpokenSeconds: 5_060.5, SinceUtc: since.UtcDateTime);

        string json = JsonSerializer.Serialize(
            DictationsView.From(KeepDictations.Last50, [], [], false, [], totals), BridgeJsonContext.Default.DictationsView);
        string none = JsonSerializer.Serialize(
            DictationsView.From(KeepDictations.Last50, [], [], false, [], totals: null), BridgeJsonContext.Default.DictationsView);

        Assert.Contains($"\"stats\":{{\"words\":12480,\"spokenSeconds\":5060.5,\"sinceMs\":{since.ToUnixTimeMilliseconds()}}}", json);
        Assert.Contains("\"stats\":null", none);
    }

    [Fact]
    public void AMalformedId_FromThePage_IsRejected()
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize("{\"id\":\"not-a-guid\"}", BridgeJsonContext.Default.DeleteDictation));
    }
}
