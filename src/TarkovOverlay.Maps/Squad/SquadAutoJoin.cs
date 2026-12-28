namespace TarkovOverlay.Maps.Squad;

/// <summary>How one auto-join attempt ended.</summary>
public enum SquadJoinOutcome
{
    /// <summary>Joined (the session is live).</summary>
    Joined,
    /// <summary>Couldn't join for now (host offline, timeout, refused, network not ready). Try again later.</summary>
    Transient,
    /// <summary>Retrying won't help (access key rejected or revoked, certificate changed, host refused).</summary>
    Permanent,
    /// <summary>Nothing to join any more (not paired, no valid name, busy with something else).</summary>
    Unavailable,
}

/// <summary>
/// 1.9.0: decides when the overlay rejoins a saved squad pairing by itself: on startup, and again when a paired
/// session ends for a temporary reason. Pure decision logic plus the backoff schedule, so it can be tested without
/// networking. One-room invites are never auto-joined.
/// </summary>
public static class SquadAutoJoin
{
    /// <summary>Waits after the 1st, 2nd, 3rd and 4th failed attempt; every later wait is <see cref="MaxRetrySeconds"/>.</summary>
    public static readonly int[] BackoffSeconds = { 5, 10, 20, 30 };
    public const int MaxRetrySeconds = 60;

    /// <summary>Delay before the next attempt, given how many attempts have failed in a row (1 = after the first failure).</summary>
    public static TimeSpan RetryDelay(int consecutiveFailures) =>
        TimeSpan.FromSeconds(consecutiveFailures >= 1 && consecutiveFailures <= BackoffSeconds.Length
            ? BackoffSeconds[consecutiveFailures - 1]
            : MaxRetrySeconds);

    /// <summary>Startup: only a saved pairing with auto-join on and a valid display name.</summary>
    public static bool ShouldStartOnStartup(bool paired, bool autoJoin, bool validName) => paired && autoJoin && validName;

    /// <summary>
    /// A session ended. Rejoin only a paired session that ended with a temporary reason, when the user didn't leave,
    /// is still paired, and auto-join is on.
    /// </summary>
    public static bool ShouldRejoinAfterEnd(bool sessionWasPaired, string? endReason, bool endedPermanently,
        bool userLeft, bool paired, bool autoJoin, bool validName) =>
        sessionWasPaired && endReason != null && !endedPermanently && !userLeft && ShouldStartOnStartup(paired, autoJoin, validName);

    /// <summary>Whether the retry loop keeps going after a failed attempt.</summary>
    public static bool ShouldRetryAfter(SquadJoinOutcome outcome) => outcome == SquadJoinOutcome.Transient;

    public static string WaitingText(string? why, TimeSpan retryIn)
    {
        int s = Math.Max(1, (int)Math.Round(retryIn.TotalSeconds));
        return string.IsNullOrWhiteSpace(why)
            ? $"Waiting for your squad host… retrying in {s}s"
            : $"Waiting for your squad host ({why})… retrying in {s}s";
    }
}

/// <summary>
/// Runs auto-join attempts until one joins, one fails permanently, or the loop is stopped (Leave, un-pair, auto-join
/// turned off, manual Join, app exit). The delay and the attempt are injected so tests control timing.
/// Callbacks may run on a worker thread.
/// </summary>
public sealed class SquadAutoJoinLoop
{
    private readonly Func<CancellationToken, Task<SquadJoinOutcome>> _attempt;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task _done = Task.CompletedTask;
    private int _failures;

    public SquadAutoJoinLoop(Func<CancellationToken, Task<SquadJoinOutcome>> attempt,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _attempt = attempt;
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
    }

    /// <summary>An attempt failed temporarily: (consecutive failures, why, delay until the next attempt).</summary>
    public event Action<int, string?, TimeSpan>? Waiting;
    /// <summary>The loop stopped without joining: the outcome that stopped it, or null when it was stopped from outside.</summary>
    public event Action<SquadJoinOutcome?>? Stopped;
    public event Action? Joined;
    /// <summary>Safe failure text of the last attempt (no addresses or secrets), if the attempt reported one.</summary>
    public string? LastFailure { get; set; }

    public bool IsRunning { get { lock (_gate) return _cts is { IsCancellationRequested: false }; } }
    public int Failures => Volatile.Read(ref _failures);
    public Task Done => _done;

    /// <summary>Starts the loop (first attempt right away). Does nothing if it is already running.</summary>
    public void Start()
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_cts is { IsCancellationRequested: false }) return;
            _cts = cts = new CancellationTokenSource();
            _failures = 0;
        }
        _done = Task.Run(() => RunAsync(cts));
    }

    /// <summary>Stops retrying (Leave, un-pair, auto-join off, manual Join, dispose).</summary>
    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate) cts = _cts;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        SquadJoinOutcome? stop = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                SquadJoinOutcome outcome;
                try { outcome = await _attempt(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception) { outcome = SquadJoinOutcome.Transient; }
                if (ct.IsCancellationRequested) break;
                if (outcome == SquadJoinOutcome.Joined) { stop = outcome; Joined?.Invoke(); return; }
                if (!SquadAutoJoin.ShouldRetryAfter(outcome)) { stop = outcome; return; }
                int failures = Interlocked.Increment(ref _failures);
                var wait = SquadAutoJoin.RetryDelay(failures);
                Waiting?.Invoke(failures, LastFailure, wait);
                try { await _delay(wait, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            lock (_gate) { if (ReferenceEquals(_cts, cts)) _cts = null; }
            cts.Dispose();
            if (stop != SquadJoinOutcome.Joined) Stopped?.Invoke(ct.IsCancellationRequested ? null : stop);
        }
    }
}
