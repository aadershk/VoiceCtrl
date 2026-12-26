using System.IO;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Transcription;

/// <summary>
/// Runs the real language-pack models through <see cref="LocalTranscriptionClient"/>: the setup
/// each <see cref="OfflineModelKind"/> needs, and the switch from one pack to another while the
/// client stays alive. Opt-in, because the models are 0.7 to 1 GB each and are not in the repo: set
/// <c>VOICECTRL_TEST_MODELS</c> to a folder holding <c>parakeet-tdt-0.6b-v3</c> and
/// <c>whisper-turbo</c> (files under their local names, see <see cref="OfflineModels"/>) and
/// <c>VOICECTRL_TEST_CLIP</c> to a 16 kHz mono WAV that says "maintenance ... Chennai". Without
/// them each test returns at once.
/// </summary>
public class RealModelSmokeTests
{
    private static readonly string? ModelsRoot = Environment.GetEnvironmentVariable("VOICECTRL_TEST_MODELS");
    private static readonly string? ClipPath = Environment.GetEnvironmentVariable("VOICECTRL_TEST_CLIP");

    private static bool Enabled => ModelsRoot is not null && ClipPath is not null;

    [Theory]
    [InlineData("European")]
    [InlineData("AllLanguages")]
    public async Task ARealPack_TranscribesTheClip(string pack)
    {
        if (!Enabled)
        {
            return;
        }

        OfflineModel model = pack == "European" ? OfflineModels.European : OfflineModels.AllLanguages;
        using var client = new LocalTranscriptionClient(BuildConfig(), modelSource: () => model, modelsRoot: ModelsRoot);

        string? text = await client.TranscribeAsync(await File.ReadAllBytesAsync(ClipPath!));

        Assert.NotNull(text);
        Assert.Contains("maintenance", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chennai", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whisper hears at most 30 s at once (ticket 09): a Dictation past that must keep its end.</summary>
    [Fact]
    public async Task AllLanguages_HearsAllOfADictationLongerThan30Seconds()
    {
        if (!Enabled)
        {
            return;
        }

        byte[] clip = await File.ReadAllBytesAsync(ClipPath!);
        (byte[] longClip, int repeats) = RepeatPastSeconds(clip, 50);
        using var client = new LocalTranscriptionClient(BuildConfig(), modelSource: () => OfflineModels.AllLanguages, modelsRoot: ModelsRoot);

        string? text = await client.TranscribeAsync(longClip);

        Assert.NotNull(text);
        int heard = text.Split("Chennai", StringSplitOptions.None).Length - 1;
        Assert.Equal(repeats, heard);
    }

    /// <summary>The clip said over and over, a short pause between, until it lasts past <paramref name="seconds"/>.</summary>
    private static (byte[] Wav, int Repeats) RepeatPastSeconds(byte[] wav, int seconds)
    {
        using var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(wav));
        byte[] once = new byte[reader.Length];
        reader.ReadExactly(once);
        byte[] pause = new byte[reader.WaveFormat.AverageBytesPerSecond / 2];

        var output = new MemoryStream();
        int repeats = 0;
        using (var writer = new NAudio.Wave.WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(output), reader.WaveFormat))
        {
            while (writer.Length < (long)seconds * reader.WaveFormat.AverageBytesPerSecond)
            {
                writer.Write(once, 0, once.Length);
                writer.Write(pause, 0, pause.Length);
                repeats++;
            }
        }

        // Read after the writer is disposed, which is when it fills in the header's lengths.
        return (output.ToArray(), repeats);
    }

    [Fact]
    public async Task SwitchingPacks_UnloadsTheOldModel_AndTheNewOneWorks()
    {
        if (!Enabled)
        {
            return;
        }

        OfflineModel current = OfflineModels.European;
        using var client = new LocalTranscriptionClient(BuildConfig(), modelSource: () => current, modelsRoot: ModelsRoot);
        byte[] clip = await File.ReadAllBytesAsync(ClipPath!);

        string? first = await client.TranscribeAsync(clip);
        current = OfflineModels.AllLanguages;
        string? second = await client.TranscribeAsync(clip);
        await client.UnloadAsync();
        current = OfflineModels.European;
        string? third = await client.TranscribeAsync(clip);

        Assert.Contains("Chennai", first, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chennai", second, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Chennai", third, StringComparison.OrdinalIgnoreCase);
    }

    private static AppConfig BuildConfig() => new()
    {
        GeminiApiKey = "",
        GeminiModelId = "gemini-test",
        DoubleTapWindowMs = 300,
        AutoHideDelayMs = 2000,
        ThinkingLevel = "low",
        StyleNotes = "",
        EnableToneAwareness = false,
        CleanupLevel = "standard",
        PromptStyleApps = [],
        ChatStyleApps = [],
        LocalModelVariant = OfflineModels.English.Directory,
        LocalNumThreads = 4,
        CompressUpload = false,
    };
}
