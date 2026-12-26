using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Downloads an offline model's files: the English model by default, or any <see cref="OfflineModel"/>
/// (the language packs). Shared by LocalTranscriptionClient's lazy first-dictation download, the
/// first-run setup window's eager download and Settings' pack downloads, all with progress.
/// </summary>
public static class LocalModelDownloader
{

    /// <summary>Where Setup puts the English model, computed without an AppConfig. First-run setup
    /// needs this before any config has been loaded.</summary>
    public static string DefaultModelDirectory => OfflineModels.English.PathUnder(UserDataPaths.Models);

    public static bool IsFullyDownloaded(string modelDirectory, OfflineModel? model = null) =>
        (model ?? OfflineModels.English).Files.All(file => File.Exists(Path.Combine(modelDirectory, file.Local)));

    /// <summary>An English model Offline can run is on disk under <paramref name="modelsRoot"/>: 4.1's,
    /// or 4.0's on an install that has it, which keeps it until the person takes the new one (4.1 · 35).</summary>
    public static bool HasEnglishModel(string modelsRoot) =>
        IsFullyDownloaded(OfflineModels.English.PathUnder(modelsRoot), OfflineModels.English) ||
        IsFullyDownloaded(OfflineModels.LegacyEnglish.PathUnder(modelsRoot), OfflineModels.LegacyEnglish);

    /// <summary>A connection that sends nothing for this long counts as dropped.</summary>
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(30);

    // One download at a time: Setup's download and a Dictation's lazy one write the same files.
    // The second caller waits, then finds the files there and returns.
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    /// <summary>What is already on disk, finished files plus any partial one, so a stopped download
    /// can show where it stopped before it resumes.</summary>
    public static long BytesOnDisk(string modelDirectory, OfflineModel? model = null) =>
        (model ?? OfflineModels.English).Files.Sum(file =>
        {
            string path = Path.Combine(modelDirectory, file.Local);
            return FileLength(path) ?? FileLength(path + ".download") ?? 0;
        });

    /// <summary>
    /// Downloads whatever is missing. A partial <c>.download</c> file left by a stopped or failed
    /// run resumes with an HTTP Range request (spec §7 Setup); a server that ignores the range
    /// sends the whole file, which then starts over. <paramref name="progress"/> gets the bytes
    /// on disk across all files, so it continues from where a stopped download left off.
    /// </summary>
    /// <exception cref="TimeoutException">The connection sent nothing for <paramref name="stallTimeout"/>.</exception>
    public static async Task DownloadAllAsync(
        string modelDirectory,
        HttpClient httpClient,
        IProgress<long>? progress,
        CancellationToken cancellationToken,
        TimeSpan? stallTimeout = null,
        OfflineModel? model = null)
    {
        model ??= OfflineModels.English;
        await DownloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(modelDirectory);
            long bytesSoFar = BytesOnDisk(modelDirectory, model);

            foreach (OfflineModelFile file in model.Files)
            {
                string destinationPath = Path.Combine(modelDirectory, file.Local);
                if (File.Exists(destinationPath))
                {
                    continue;
                }

                bytesSoFar = await DownloadCheckedFileAsync(
                    model, file, destinationPath, bytesSoFar, httpClient, progress, stallTimeout ?? DefaultStallTimeout, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            DownloadGate.Release();
        }
    }

    /// <summary>
    /// Downloads one file and checks it against its hash. A file that doesn't match is deleted and
    /// fetched once more from the start: the usual cause is a resumed download whose two halves
    /// don't belong together, or a connection that closed early without an error. A second
    /// mismatch fails the download, which Setup and Settings show as stopped, with Try again.
    /// </summary>
    private static async Task<long> DownloadCheckedFileAsync(
        OfflineModel model,
        OfflineModelFile file,
        string destinationPath,
        long bytesSoFar,
        HttpClient httpClient,
        IProgress<long>? progress,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        const int Attempts = 2;
        for (int attempt = 1; ; attempt++)
        {
            bytesSoFar = await DownloadFileAsync(model, file, destinationPath, bytesSoFar, httpClient, progress, stallTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (file.Sha256 is not { } expected || await HashMatchesAsync(destinationPath, expected, cancellationToken).ConfigureAwait(false))
            {
                SimpleFileLogger.LogInfo($"Downloaded offline model file {file.Remote}.");
                return bytesSoFar;
            }

            bytesSoFar -= FileLength(destinationPath) ?? 0;
            File.Delete(destinationPath);
            if (attempt == Attempts)
            {
                throw new InvalidDataException($"The downloaded file {file.Remote} does not match its expected checksum.");
            }

            SimpleFileLogger.LogInfo($"Offline model file {file.Remote} did not match its checksum; downloading it again from the start.");
        }
    }

    private static async Task<long> DownloadFileAsync(
        OfflineModel model,
        OfflineModelFile file,
        string destinationPath,
        long bytesSoFar,
        HttpClient httpClient,
        IProgress<long>? progress,
        TimeSpan stallTimeout,
        CancellationToken cancellationToken)
    {
        string fileName = file.Remote;
        string url = file.Url ?? $"https://huggingface.co/{model.Repo}/resolve/{model.Revision}/{fileName}";
        string tempPath = destinationPath + ".download";
        long partial = FileLength(tempPath) ?? 0;

        SimpleFileLogger.LogInfo(partial > 0
            ? $"Resuming offline model file {fileName} from {partial} bytes..."
            : $"Downloading offline model file {fileName} (one-time)...");

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (partial > 0)
        {
            request.Headers.Range = new RangeHeaderValue(partial, null);
        }

        using (HttpResponseMessage response = await httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false))
        {
            // The partial file already holds the whole file: the last run stopped just before the rename.
            if (partial > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Move(tempPath, destinationPath, overwrite: true);
                return bytesSoFar;
            }

            response.EnsureSuccessStatusCode();

            bool resumed = partial > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!resumed)
            {
                bytesSoFar -= partial;
            }

            await using FileStream fileStream = new(tempPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None);
            await using Stream responseStream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            byte[] buffer = new byte[81920];
            int bytesRead;
            while ((bytesRead = await ReadWithStallTimeoutAsync(responseStream, buffer, stallTimeout, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                bytesSoFar += bytesRead;
                progress?.Report(bytesSoFar);
            }
        }

        File.Move(tempPath, destinationPath, overwrite: true);
        return bytesSoFar;
    }

    private static async Task<bool> HashMatchesAsync(string path, string expectedHex, CancellationToken cancellationToken)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return string.Equals(Convert.ToHexString(hash), expectedHex, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<int> ReadWithStallTimeoutAsync(Stream stream, byte[] buffer, TimeSpan stallTimeout, CancellationToken cancellationToken)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stall.CancelAfter(stallTimeout);
        try
        {
            return await stream.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The model download sent nothing for {stallTimeout.TotalSeconds:0} s.");
        }
    }

    private static long? FileLength(string path) => File.Exists(path) ? new FileInfo(path).Length : null;
}
