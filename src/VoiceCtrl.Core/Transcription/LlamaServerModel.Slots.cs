using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>The rules the server keeps on disk between its runs (llama-server's slot files). Kept
/// apart so the model stays under the 500-line limit.</summary>
internal sealed partial class LlamaServerModel
{
    /// <summary>The name <paramref name="request"/>'s rules are saved under. Per-app rules are named by
    /// everything before the transcript (rules, examples, app notes), which is what a later request
    /// finds already read.</summary>
    internal static string FileFor(KeptRules rules, ModelRequest request)
    {
        if (!rules.PerApp)
        {
            return rules.File;
        }

        string before = string.Join('\u0001', request.Examples.SelectMany(example => new[] { example.User, example.Assistant }).Prepend(request.System));
        return $"{rules.File}-{Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(before)))[..12].ToLowerInvariant()}";
    }

    /// <summary>When <paramref name="rules"/>' slot was last given other rules, puts their saved copy
    /// back first. Without one the request reads them (or the server finds them in its memory cache,
    /// which holds what this run of it has read).</summary>
    private async Task HoldAsync(Uri baseAddress, KeptRules rules, string file, CancellationToken cancellationToken)
    {
        string? held = _holding[rules.Slot];
        if (held == file)
        {
            return;
        }

        _holding[rules.Slot] = file;
        if (await SlotActionAsync(baseAddress, rules.Slot, file, "restore", cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        // No copy of this app's rules yet. Another app's share all but their notes: a slot holding them
        // keeps them, and an empty one gets the copy used last, so only this app's notes are read.
        if (rules.PerApp && !IsCopyOf(held, rules) && NewestCopy(rules) is { } newest)
        {
            await SlotActionAsync(baseAddress, rules.Slot, newest, "restore", cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsCopyOf(string? file, KeptRules rules) => file == rules.File || file?.StartsWith(rules.File + "-", StringComparison.Ordinal) == true;

    /// <summary>The saved copies of per-app rules, 4.0's one file among them.</summary>
    private IEnumerable<string> Copies(KeptRules rules) => _slotFolder is null || !Directory.Exists(_slotFolder)
        ? []
        : Directory.EnumerateFiles(_slotFolder, $"{rules.File}*.bin").Where(path => IsCopyOf(Path.GetFileNameWithoutExtension(path), rules));

    /// <summary>The copy used last: restoring or saving one stamps it.</summary>
    private string? NewestCopy(KeptRules rules) =>
        Copies(rules).OrderByDescending(File.GetLastWriteTimeUtc).Select(Path.GetFileNameWithoutExtension).FirstOrDefault();

    private static string SlotFile(string file) => $"{file}.bin";

    /// <summary>False until <paramref name="rules"/> have been read once and saved: the next read of
    /// them is cold. Any app's cleanup rules count, since they differ only in their notes. The benches
    /// keep nothing and never wait on a cold read, so they count as saved.</summary>
    public bool HasSavedRules(KeptRules rules) =>
        _slotFolder is null || (rules.PerApp ? Copies(rules).Any() : File.Exists(Path.Combine(_slotFolder, SlotFile(rules.File))));

    /// <summary>
    /// Saves or restores one slot's processed prompt (llama-server's slot files): 0.4 s to save and
    /// 0.2 s to restore what took 36 s to read (Better model, Ryzen 7 4800HS, 2026-10-21). Best-effort:
    /// a file the server can't use (another server version, a damaged write) is deleted, and the next
    /// prime reads the rules afresh and saves them again. A restored copy is stamped as just used, so
    /// the per-app copies used longest ago are the ones let go.
    /// </summary>
    private async Task<bool> SlotActionAsync(Uri baseAddress, int slot, string name, string action, CancellationToken cancellationToken)
    {
        if (_slotFolder is null)
        {
            return false;
        }

        string file = Path.Combine(_slotFolder, SlotFile(name));
        try
        {
            if (action == "restore" && !File.Exists(file))
            {
                return false;
            }

            using HttpResponseMessage response = await _http
                .PostAsJsonAsync(new Uri(baseAddress, $"slots/{slot}?action={action}"), new JsonObject { ["filename"] = SlotFile(name) }, cancellationToken)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                if (action == "restore")
                {
                    try
                    {
                        File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Only the order copies are let go in.
                    }
                }

                SimpleFileLogger.LogInfo($"Smart cleanup: {(action == "save" ? "saved" : "restored")} the {name} rules in slot {slot}.");
                return true;
            }

            SimpleFileLogger.LogInfo($"Smart cleanup: could not {action} slot {slot} ({(int)response.StatusCode}); it is read afresh.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            SimpleFileLogger.LogInfo($"Smart cleanup: could not {action} slot {slot} ({ex.GetType().Name}); it is read afresh.");
        }

        if (action == "restore")
        {
            TryDelete(file);
        }

        return false;
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Overwritten by the next save instead.
        }
    }
}
