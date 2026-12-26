using VoiceCtrl.Core.Config;

namespace VoiceCtrl.Core.Transcription;

/// <summary>How sherpa-onnx has to be configured to run a model.</summary>
public enum OfflineModelKind
{
    /// <summary>encoder, decoder, joiner and tokens: the Parakeet-TDT (NeMo transducer) models.</summary>
    NemoTransducer,

    /// <summary>encoder, decoder and tokens: a Whisper export.</summary>
    Whisper,

    /// <summary>conv frontend, encoder, decoder and a tokenizer folder: a Qwen3-ASR export.</summary>
    Qwen3Asr,

    /// <summary>A language model (a GGUF file) with the <c>llama-server</c> that runs it: Smart cleanup.</summary>
    LanguageModel,
}

/// <param name="Remote">The file's name in the Hugging Face repo.</param>
/// <param name="Local">The name it is saved under, the same for every model of one kind, so the
/// recognizer setup never depends on how a repo named its files.</param>
/// <param name="Url">Where to fetch it when that is not the model's Hugging Face repo.</param>
/// <param name="Sha256">The file's hash, lower-case hex. A download that does not match is deleted
/// and fails, so a changed or tampered file is never run.</param>
public sealed record OfflineModelFile(string Remote, string Local, string? Url = null, string? Sha256 = null);

/// <summary>One downloadable offline speech model: where it comes from, what is in it, how big it is.</summary>
/// <param name="Directory">The folder under <c>models\</c> it is kept in.</param>
/// <param name="ApproxBytes">The sum of the files, for progress. Never trusted for correctness.</param>
/// <param name="Revision">The repo commit its files are fetched from. Pinned for every model that
/// ships, so the files can't change under their hashes.</param>
public sealed record OfflineModel(
    string Directory,
    string Repo,
    OfflineModelKind Kind,
    IReadOnlyList<OfflineModelFile> Files,
    long ApproxBytes,
    string Revision = "main")
{
    /// <summary>The model's folder under the models root.</summary>
    public string PathUnder(string modelsRoot) => System.IO.Path.Combine(modelsRoot, Directory);
}

/// <summary>
/// The models VoiceCtrl can run Offline. Sizes are the real int8 files. See
/// <see cref="OfflinePackCatalog"/> for what the Settings row says about them.
/// <para>
/// The shipped models are pinned to a repo commit and every file carries its SHA-256 (ticket
/// 4.1 · 13), so a cut-off or damaged download is caught before the recogniser tries to load it. The
/// ONNX hashes are Hugging Face's own LFS ones; the token files were hashed after fetching them at the
/// pinned commit.
/// </para>
/// <para>
/// 4.1 · 34 moved English to Parakeet Unified and European to Parakeet Ultra (fewer word errors, same
/// size). 4.0's models are kept as the <c>Legacy</c> ones: an install that has one keeps running it
/// until the person accepts Settings' one-click offer, and never switches by itself (4.1 · 35).
/// </para>
/// </summary>
public static class OfflineModels
{
    /// <summary>
    /// The English model from Setup (4.1): Parakeet Unified 0.6B int8, Handy's default English model,
    /// exported for sherpa-onnx by its author. NVIDIA Open Model License. Plain (greedy) decoding only:
    /// hotwords made it drop whole sentences on 20-26 s pieces (4.1 · 34), so the Dictionary reaches it
    /// through the corrector alone (<see cref="HotwordBias"/> leaves it out).
    /// </summary>
    public static OfflineModel English { get; } = new(
        "parakeet-unified-en-0.6b",
        "csukuangfj2/sherpa-onnx-nemo-parakeet-unified-en-0.6b-int8-non-streaming",
        OfflineModelKind.NemoTransducer,
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", Sha256: "6716910b7a0833997fec7a410494c995d70124001a0e9b66d6370d6aced577e0"),
            new("decoder.int8.onnx", "decoder.int8.onnx", Sha256: "a5e223392c90e75f8144cdb5eb95af7625db389e39edef2bd1a9c872b3298fe6"),
            new("joiner.int8.onnx", "joiner.int8.onnx", Sha256: "869f43f7d24595c55581ad3bf249a935fb8a71389fbdaa7504b9f46f93140f8a"),
            new("tokens.txt", "tokens.txt", Sha256: "dc0b4584ab2e4ddbf888425c076c61b736e7356a015250db7d307e6f1a8188ff"),
        ],
        663_043_117,
        Revision: "8c3a10fb13408c7a7054f6898958bf1c64a8d6c7");

    /// <summary>4.0's English model, Parakeet TDT v2, in the folder 4.0 installed it to. Still runs on
    /// an install that has it, with hotwords, until the person takes the new one.</summary>
    public static OfflineModel LegacyEnglish { get; } = new(
        ConfigLoader.DefaultLocalModelVariant,
        "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8",
        OfflineModelKind.NemoTransducer,
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", Sha256: "a32b12d17bbbc309d0686fbbcc2987b5e9b8333a7da83fa6b089f0a2acd651ab"),
            new("decoder.int8.onnx", "decoder.int8.onnx", Sha256: "b6bb64963457237b900e496ee9994b59294526439fbcc1fecf705b31a15c6b4e"),
            new("joiner.int8.onnx", "joiner.int8.onnx", Sha256: "7946164367946e7f9f29a122407c3252b680dbae9a51343eb2488d057c3c43d2"),
            new("tokens.txt", "tokens.txt", Sha256: "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d"),
        ],
        700L * 1024 * 1024,
        Revision: "1ab9323565ddb038682214b292f588070a538ce2");

    /// <summary>
    /// The European pack (4.1): Parakeet Ultra int8, Moondream's post-trained Parakeet v3 (CC-BY-4.0),
    /// in a third-party sherpa-onnx export whose files match its published SHA256SUMS. Same 25
    /// languages and tokens as v3.
    /// </summary>
    public static OfflineModel European { get; } = new(
        "parakeet-ultra",
        "leogaudin/sherpa-onnx-nemo-parakeet-ultra-int8",
        OfflineModelKind.NemoTransducer,
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", Sha256: "8bd3b8dc07056def6dfd19910e9f90c9e1a4e7e20901f58bdfe2a570a8081a2a"),
            new("decoder.int8.onnx", "decoder.int8.onnx", Sha256: "94373c6405c8149d1c9d1e9862514e0e3e88dab1c7de18fac9d5df9c6ba5efdd"),
            new("joiner.int8.onnx", "joiner.int8.onnx", Sha256: "8a71aaccfdba3d451775507a889afd2257d2e754463fd81095a8c8f290f924c2"),
            new("tokens.txt", "tokens.txt", Sha256: "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ],
        670_576_831,
        Revision: "f7bc472677ff70be95cdb0ef9df509fee6f5ec0b");

    /// <summary>4.0's European pack, Parakeet TDT v3, kept running where it is installed until the
    /// person takes Ultra.</summary>
    public static OfflineModel LegacyEuropean { get; } = new(
        "parakeet-tdt-0.6b-v3",
        "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8",
        OfflineModelKind.NemoTransducer,
        [
            new("encoder.int8.onnx", "encoder.int8.onnx", Sha256: "acfc2b4456377e15d04f0243af540b7fe7c992f8d898d751cf134c3a55fd2247"),
            new("decoder.int8.onnx", "decoder.int8.onnx", Sha256: "179e50c43d1a9de79c8a24149a2f9bac6eb5981823f2a2ed88d655b24248db4e"),
            new("joiner.int8.onnx", "joiner.int8.onnx", Sha256: "3164c13fc2821009440d20fcb5fdc78bff28b4db2f8d0f0b329101719c0948b3"),
            new("tokens.txt", "tokens.txt", Sha256: "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d"),
        ],
        670_478_772,
        Revision: "2bda32ec70b097a55adaa07d9a7173915b43cc78");

    /// <summary>Whisper turbo. Large-v3 would be 1.78 GB and several times slower for little gain.</summary>
    public static OfflineModel AllLanguages { get; } = new(
        "whisper-turbo",
        "csukuangfj/sherpa-onnx-whisper-turbo",
        OfflineModelKind.Whisper,
        [
            new("turbo-encoder.int8.onnx", "encoder.int8.onnx", Sha256: "b02dcdf54f348741e93fe732b67d933c8dcb6735655f710640143081db38878b"),
            new("turbo-decoder.int8.onnx", "decoder.int8.onnx", Sha256: "20accd02388482eb3a46bd615631adfdc85e1eb2c7db9ea3f02a40ffe6b81547"),
            new("turbo-tokens.txt", "tokens.txt", Sha256: "b34b360dbb493e781e479794586d661700670d65564001f23024971d1f2fa126"),
        ],
        1_036_613_791,
        Revision: "2ca6ff69fc878651b770880507669577ac41c2ff");

    /// <summary>Qwen3-ASR 0.6B int8 (Apache 2.0, 30 languages): the candidate to replace Whisper turbo
    /// for All languages (ticket 4.1 · 11). Not offered in Settings yet; the bench runs it.</summary>
    public static OfflineModel Qwen3Asr { get; } = new(
        "qwen3-asr-0.6b",
        "csukuangfj/sherpa-onnx-qwen3-asr-0.6B-int8-2026-03-25",
        OfflineModelKind.Qwen3Asr,
        [
            new("conv_frontend.onnx", "conv_frontend.onnx"),
            new("encoder.int8.onnx", "encoder.int8.onnx"),
            new("decoder.int8.onnx", "decoder.int8.onnx"),
            new("tokenizer/vocab.json", "tokenizer/vocab.json"),
            new("tokenizer/merges.txt", "tokenizer/merges.txt"),
            new("tokenizer/tokenizer_config.json", "tokenizer/tokenizer_config.json"),
        ],
        982_554_174);

    /// <summary>The model a pack downloads now; <see cref="OfflinePack.None"/> is English.</summary>
    public static OfflineModel For(OfflinePack pack) => pack switch
    {
        OfflinePack.European => European,
        OfflinePack.AllLanguages => AllLanguages,
        _ => English,
    };

    /// <summary>The 4.0 model a pack replaced, which an install that has it keeps running; null when
    /// the pack's model did not change in 4.1.</summary>
    public static OfflineModel? LegacyFor(OfflinePack pack) => pack switch
    {
        OfflinePack.None => LegacyEnglish,
        OfflinePack.European => LegacyEuropean,
        _ => null,
    };
}

/// <summary>What Settings says about a pack, all from one place (measured 2026-09-30, ticket 22).</summary>
/// <param name="Languages">"About" for the Whisper pack: it lists 99.</param>
/// <param name="Slower">Slower than English: the Whisper pack decodes a 10 s clip in about 7 s on a
/// 4-thread CPU where the others take under 1 s.</param>
public sealed record OfflinePackInfo(OfflinePack Pack, long Bytes, int Languages, bool Slower);

public static class OfflinePackCatalog
{
    public static IReadOnlyList<OfflinePackInfo> All { get; } =
    [
        new(OfflinePack.European, OfflineModels.European.ApproxBytes, 25, Slower: false),
        new(OfflinePack.AllLanguages, OfflineModels.AllLanguages.ApproxBytes, 99, Slower: true),
    ];
}
