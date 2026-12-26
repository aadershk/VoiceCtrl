using System.Net.Http;
using System.Runtime.ExceptionServices;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Online;

/// <summary>
/// A provider's primary model, then its backup (ticket 60). The primary gets a short "first answer"
/// deadline. When it passes, the backup is asked too and the first good answer wins (4.1 · 42): a slow
/// primary still counts if it beats the backup, and a busy or silent one costs seconds, not the whole
/// request timeout. A model that fails or is busy hands over at once. A refused key is not retried:
/// the backup uses the same key.
/// </summary>
public static class ModelAttempts
{
    /// <summary>4 s for a short clip, plus a tenth of a second per second of audio: a minute gets 10 s,
    /// a 4-minute piece 28 s. On a normal day 3.6 Flash answered short clips in 1-2 s and minutes in
    /// 2-10 s (4.1 · 38); NVIDIA's omni answers in about 1 s.</summary>
    public static TimeSpan AudioDeadline(int wavByteCount) =>
        TimeSpan.FromSeconds(4 + wavByteCount / 32_000.0 * 0.1);

    /// <summary>5 s for a short text, plus a second per 250 characters (a page gets about 20 s).
    /// super-vl and ultra answered short text in 0.5-2 s.</summary>
    public static TimeSpan TextDeadline(int characters) =>
        TimeSpan.FromSeconds(5 + characters / 250.0);

    /// <summary>Runs <paramref name="attempt"/> with the first model, and with the next one when the
    /// first gives no answer within <paramref name="firstAnswer"/> or fails in a way the next could
    /// get past (busy, unreachable, an unusable answer). The first answer from any of them is
    /// returned and the others are cancelled. A failure no other model would get past (a refused key)
    /// is thrown at once; when every model has failed, the last failure is thrown as it was.</summary>
    public static async Task<T> RunAsync<T>(
        IReadOnlyList<string> models,
        TimeSpan firstAnswer,
        Func<string, CancellationToken, Task<T>> attempt,
        string job,
        CancellationToken cancellationToken)
    {
        // A model out of its daily requests is skipped until the reset while another can answer (4.1 · 69).
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<string> rested = [.. models.Where(model => !IsResting(model, now))];
        models = rested.Count > 0 ? rested : models;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = new Dictionary<Task<T>, string>();
        int next = 0;
        // Awaited inside, so an attempt that throws before its first await fails its task like any other.
        async Task<T> Ask(string model) => await attempt(model, stop.Token).ConfigureAwait(false);
        void Start() => running[Ask(models[next])] = models[next++];

        try
        {
            Start();
            while (true)
            {
                Task deadline = next < models.Count ? Task.Delay(firstAnswer, stop.Token) : Task.Delay(Timeout.Infinite, stop.Token);
                Task done = await Task.WhenAny(running.Keys.Append(deadline)).ConfigureAwait(false);
                if (done == deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SimpleFileLogger.LogInfo($"{job}: {string.Join(", ", running.Values)} no answer in {firstAnswer.TotalSeconds:0} s; asking {models[next]} too");
                    Start();
                    continue;
                }

                var finished = (Task<T>)done;
                string model = running[finished];
                running.Remove(finished);
                try
                {
                    return await finished.ConfigureAwait(false);
                }
                catch (OnlineServiceException ex) when (IsDailyCap(ex))
                {
                    RestUntilReset(model, DateTimeOffset.UtcNow);
                    if (cancellationToken.IsCancellationRequested || (running.Count == 0 && next >= models.Count))
                    {
                        throw;
                    }

                    SimpleFileLogger.LogInfo($"{job}: {model} is out of today's requests; skipped until the reset");
                    if (next < models.Count)
                    {
                        Start();
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsWorthTheBackup(ex) &&
                                           (running.Count > 0 || next < models.Count))
                {
                    string then = next < models.Count ? $"trying {models[next]}" : $"waiting for {string.Join(", ", running.Values)}";
                    SimpleFileLogger.LogInfo($"{job}: {model} {OnlineFailures.Describe(ex)}; {then}");
                    if (next < models.Count)
                    {
                        Start();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ExceptionDispatchInfo.Capture(ex).Throw();
            throw;
        }
        finally
        {
            // The answer is in (or every model failed): stop whatever is still asking.
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    // shortcut: kept per model for this run of the app, not per key; a new key's first Dictation of the day
    // still skips the capped model. Key it by key too if people switch keys mid-day.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> RestingUntil = new();

    /// <summary>Gemini's free tier counts requests a day per model (3.6 Flash: 20, 2026-12-11); its 429 says "per day".</summary>
    internal static bool IsDailyCap(OnlineServiceException ex) =>
        ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests && ex.Message.Contains("per day", StringComparison.OrdinalIgnoreCase);

    internal static bool IsResting(string model, DateTimeOffset now) => RestingUntil.TryGetValue(model, out DateTimeOffset until) && now < until;

    /// <summary>Daily quotas reset at midnight Pacific time.</summary>
    internal static void RestUntilReset(string model, DateTimeOffset now) => RestingUntil[model] = NextPacificMidnight(now);

    internal static DateTimeOffset NextPacificMidnight(DateTimeOffset now)
    {
        TimeZoneInfo pacific;
        try
        {
            pacific = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            return now.AddHours(24);
        }

        DateTime localMidnight = TimeZoneInfo.ConvertTime(now, pacific).Date.AddDays(1);
        return new DateTimeOffset(localMidnight, pacific.GetUtcOffset(localMidnight));
    }

    private static bool IsWorthTheBackup(Exception ex) => ex switch
    {
        // An empty balance is the key's, so the backup model would only get the same answer.
        OnlineServiceException service => OnlineFailures.IsTransient(service) && !OnlineFailures.IsOutOfCredit(service),
        _ => ex is OperationCanceledException or HttpRequestException,
    };
}
