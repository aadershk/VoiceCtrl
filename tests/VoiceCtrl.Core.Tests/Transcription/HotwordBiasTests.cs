using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Transcription;

public sealed class HotwordBiasTests
{
    private static readonly IReadOnlyList<DictionaryEntry> Dictionary = [new("Schiphol", []), new("Aadersh", [])];

    [Fact]
    public void Only4_0sEnglishModel_IsBiasedTowardTheDictionary()
    {
        Assert.Equal(["Schiphol", "Aadersh"], HotwordBias.TermsFor(OfflineModels.LegacyEnglish, Dictionary));
    }

    [Fact]
    public void ParakeetUnified_IsNeverBiased_SinceHotwordsDroppedWholeSentencesOnIt()
    {
        // 4.1 · 34: beam search with hotwords lost whole sentences on 20-26 s pieces.
        Assert.Empty(HotwordBias.TermsFor(OfflineModels.English, Dictionary));
        Assert.Empty(HotwordBias.TermsFor(OfflineModels.European, Dictionary));
        Assert.Empty(HotwordBias.TermsFor(OfflineModels.LegacyEuropean, Dictionary));
    }
}
