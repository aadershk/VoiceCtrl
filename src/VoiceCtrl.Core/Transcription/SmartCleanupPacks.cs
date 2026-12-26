using System.IO;
using System.IO.Compression;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The language model Smart cleanup runs, Standard, and the retired ones a PC may still have, each downloaded with the <c>llama-server</c> that runs
/// it. Every file is pinned to an exact revision and checked against its SHA-256 (research 33 §7), so
/// a re-uploaded or tampered file is refused. The weights are Apache-2.0 (Qwen, Gemma 4) and the server
/// is MIT (llama.cpp); all are in THIRD-PARTY-NOTICES.md.
/// </summary>
public static class SmartCleanupPacks
{
    public const string ModelFile = "model.gguf";
    public const string ServerArchive = "llama-server.zip";

    /// <summary>Gemma 4's own MTP drafter: it guesses the next few tokens and the model checks them in
    /// one batch, so writing is ~1.3–1.7× faster (4.1 · 87/88; owner took the small wording changes).
    /// Optional: Standard runs without it while it downloads.</summary>
    public const string DrafterFile = "drafter.gguf";

    private const string ServerUrl =
        "https://github.com/ggml-org/llama.cpp/releases/download/b11429/llama-b11429-bin-win-cpu-x64.zip";

    private const string ServerSha256 = "1283323272b04cd07905816a597a0da810918102de958f4ff6f7bbaa70ed2efe";
    private const long ServerBytes = 19_398_918;

    /// <summary>Gemma 4 E2B instruct Q4_K_M, unsloth's quantisation of the official weights: Standard
    /// since 4.1 (4.1 · 11: 37 of 50 per-app targets against Qwen3-1.7B's 30, 2.8 GB of memory, a
    /// quarter slower writing). Its own folder, so a 4.0 Standard install is never taken for it.</summary>
    public static OfflineModel Standard { get; } = new(
        "llm-gemma4-e2b",
        "unsloth/gemma-4-E2B-it-GGUF",
        OfflineModelKind.LanguageModel,
        [
            new("gemma-4-E2B-it-Q4_K_M.gguf", ModelFile,
                "https://huggingface.co/unsloth/gemma-4-E2B-it-GGUF/resolve/0314792d7f1f7e229411f620751375812bb9faf2/gemma-4-E2B-it-Q4_K_M.gguf",
                "740185b21d22ceb83a11c3aa62ad5842ef32c70f6096d756bbee85a1e4ec34b8"),
            new("llama-server.zip", ServerArchive, ServerUrl, ServerSha256),

            // No GGUF from Google yet; AtomicChat's Q8_0 conversion of google/gemma-4-E2B-it-assistant
            // (Apache-2.0) is the one 4.1 · 87 measured.
            new("gemma-4-E2B-it-assistant.Q8_0.gguf", DrafterFile,
                "https://huggingface.co/AtomicChat/gemma-4-E2B-it-assistant-GGUF/resolve/c540008a0f33650558acdc87c823f7d1591191e3/gemma-4-E2B-it-assistant.Q8_0.gguf",
                "bbb29c822cad3df242fd0f75fc0928a29e90bdd52aa1625b2d6bff476b739095"),
        ],
        3_106_738_272 + ServerBytes + 97_817_696);

    /// <summary>4.0's Standard, Qwen3-1.7B Q4_K_M: retired (4.1 · 79, owner: moved like Better).</summary>
    public static OfflineModel LegacyStandard { get; } = new(
        "llm-qwen3-1.7b",
        "unsloth/Qwen3-1.7B-GGUF",
        OfflineModelKind.LanguageModel,
        [
            new("Qwen3-1.7B-Q4_K_M.gguf", ModelFile,
                "https://huggingface.co/unsloth/Qwen3-1.7B-GGUF/resolve/d7f544eead698dbd1f15126ef60b45a1e1933222/Qwen3-1.7B-Q4_K_M.gguf",
                "b139949c5bd74937ad8ed8c8cf3d9ffb1e99c866c823204dc42c0d91fa181897"),
            new("llama-server.zip", ServerArchive, ServerUrl, ServerSha256),
        ],
        1_107_409_472 + ServerBytes);

    /// <summary>Better, Qwen3-4B-Instruct-2507 Q4_K_M: retired (4.1 · 76, owner: Standard reached 97.9%
    /// of it, 1.1 GB lighter and faster on every PC, 4.1 · 75).</summary>
    public static OfflineModel Better { get; } = new(
        "llm-qwen3-4b",
        "unsloth/Qwen3-4B-Instruct-2507-GGUF",
        OfflineModelKind.LanguageModel,
        [
            new("Qwen3-4B-Instruct-2507-Q4_K_M.gguf", ModelFile,
                "https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF/resolve/a06e946bb6b655725eafa393f4a9745d460374c9/Qwen3-4B-Instruct-2507-Q4_K_M.gguf",
                "3605803b982cb64aead44f6c1b2ae36e3acdb41d8e46c8a94c6533bc4c67e597"),
            new("llama-server.zip", ServerArchive, ServerUrl, ServerSha256),
        ],
        2_497_281_120 + ServerBytes);

    /// <summary>
    /// Models a 4.0 or earlier 4.1 install may still have. Never downloaded again: a complete one
    /// cleans only until Standard is in, then its files go (4.1 · 79). Better comes first, so a PC
    /// that has both runs the better of the two meanwhile.
    /// </summary>
    public static IReadOnlyList<OfflineModel> Retired { get; } = [Better, LegacyStandard];

    /// <summary>The server inside a finished pack folder, unpacking it on first use. Null when the
    /// pack is not complete or its archive does not hold the server.</summary>
    public static string? ServerExe(string packFolder)
    {
        string exe = Path.Combine(packFolder, "server", "llama-server.exe");
        if (File.Exists(exe))
        {
            return exe;
        }

        string archive = Path.Combine(packFolder, ServerArchive);
        if (!File.Exists(archive))
        {
            return null;
        }

        string target = Path.Combine(packFolder, "server");
        try
        {
            ZipFile.ExtractToDirectory(archive, target, overwriteFiles: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }

        return File.Exists(exe) ? exe : null;
    }

    public static string ModelPath(string packFolder) => Path.Combine(packFolder, ModelFile);

    /// <summary>The model's files without the optional drafter: what it needs to run.</summary>
    public static OfflineModel WithoutDrafter(OfflineModel model) =>
        model with { Files = model.Files.Where(file => file.Local != DrafterFile).ToList() };
}
