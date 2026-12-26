using System.IO;
using VoiceCtrl.Core.Logging;
using Xunit;

namespace VoiceCtrl.Core.Tests.Diagnostics;

public class SimpleFileLoggerTests
{
    /// <summary>4.1 · 38 found lines written at the same moment missing from the log.</summary>
    [Fact]
    public async Task LinesWrittenAtTheSameMoment_AreAllKept()
    {
        string tag = Guid.NewGuid().ToString("N");
        const int threads = 8, lines = 50;

        await Task.WhenAll(Enumerable.Range(0, threads).Select(thread => Task.Run(() =>
        {
            for (int line = 0; line < lines; line++)
            {
                SimpleFileLogger.LogInfo($"{tag} {thread}.{line}");
            }
        })));

        // Other tests may be appending to the same file now: read without blocking them.
        using var stream = new FileStream(SimpleFileLogger.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        string log = await reader.ReadToEndAsync();
        Assert.Equal(threads * lines, log.Split('\n').Count(line => line.Contains(tag, StringComparison.Ordinal)));
    }
}
