using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Online;
using VoiceCtrl.Core.Rewrite;
using Xunit;

namespace VoiceCtrl.Core.Tests.Rewrite;

public class GeminiRewriteThinkingTests
{
    /// <summary>4.1 · 88: Flash-Lite rewrites on its fastest level; a model that refuses "minimal" keeps
    /// the configured one.</summary>
    [Theory]
    [InlineData(OnlinePresets.GeminiFlashLite, "minimal")]
    [InlineData(OnlinePresets.GeminiFlash, "low")]
    public void ARewrite_AsksFlashLiteForMinimalThinking_OnlyFlashLite(string model, string level)
    {
        GeminiRewriteClient client = new(ConfigLoader.Load(new UserSettings(), "test-key"), null, () => "test-key");

        Assert.Equal(level, client.ThinkingFor(model));
    }
}
