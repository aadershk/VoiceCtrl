using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Rewrite;

/// <summary>The local speech model, asked for the words of a spoken instruction and nothing else:
/// no Smart cleanup, since an instruction is not a Dictation to tidy.</summary>
public interface IInstructionTranscriber
{
    /// <summary>The instruction's words, or null when there was no speech.</summary>
    Task<string?> TranscribeInstructionAsync(byte[] wavBytes, CancellationToken cancellationToken);

    Task PrewarmAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Offline rewrite: the speech model writes the instruction down, the local language model (the one
/// Smart cleanup uses) applies it. It needs the model on disk but not the Smart cleanup switch,
/// which is about Dictations.
/// </summary>
/// <param name="savedRewrites">The Saved rewrites, read at each rewrite, so saying one's name applies
/// its instruction (4.1 · 19); null for none.</param>
internal sealed class LocalRewriteClient(
    IInstructionTranscriber instructions,
    SmartCleanupService languageModel,
    PersonalizationStore personalization,
    Func<IReadOnlyList<SavedRewrite>>? savedRewrites = null) : IRewriteClient
{
    public Task<string?> HearAsync(byte[] instructionAudio, CancellationToken cancellationToken) =>
        instructions.TranscribeInstructionAsync(instructionAudio, cancellationToken);

    public async Task<RewriteOutcome> RewriteAsync(byte[] instructionAudio, string source, CancellationToken cancellationToken, string? heard = null)
    {
        if (Refusal(source) is { } refused)
        {
            return refused;
        }

        string? instruction = heard ?? await instructions.TranscribeInstructionAsync(instructionAudio, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(instruction))
        {
            return RewriteOutcome.NoInstruction;
        }

        return await RunAsync(SavedRewriteNames.Resolve(instruction, savedRewrites?.Invoke() ?? []), source, cancellationToken).ConfigureAwait(false);
    }

    public Task<RewriteOutcome> ApplyAsync(string instruction, string source, CancellationToken cancellationToken) =>
        Refusal(source) is { } refused ? Task.FromResult(refused) : RunAsync(instruction, source, cancellationToken);

    /// <summary>Why the local model won't be asked: it isn't on disk, or the text would take minutes.</summary>
    private RewriteOutcome? Refusal(string source) =>
        !languageModel.IsInstalled ? RewriteOutcome.NeedsLanguageModel
        : source.Length > RewriteText.MaxOfflineChars ? RewriteOutcome.CouldNotRewrite
        : null;

    private async Task<RewriteOutcome> RunAsync(string instruction, string source, CancellationToken cancellationToken)
    {
        string? rewritten = await languageModel.Rewrite(instruction, source, personalization.Dictionary, cancellationToken).ConfigureAwait(false);
        return rewritten is null ? RewriteOutcome.CouldNotRewrite : RewriteOutcome.Rewritten(rewritten);
    }

    public Task ReadAheadAsync(string source, CancellationToken cancellationToken) =>
        Refusal(source) is null ? languageModel.ReadAhead(source, personalization.Dictionary, cancellationToken) : Task.CompletedTask;

    public Task PrewarmAsync(CancellationToken cancellationToken = default) =>
        Task.WhenAll(
            instructions.PrewarmAsync(cancellationToken),
            languageModel.IsInstalled ? languageModel.PrimeRewrite(cancellationToken) : Task.CompletedTask);
}
