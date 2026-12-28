using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using TarkovOverlay.Maps.Squad;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

/// <summary>1.9.0: squad auto-join on startup. Fake hosts/keys only.</summary>
public class SquadAutoJoinTests
{
    private static readonly TimeSpan T = TimeSpan.FromSeconds(10);

    [Fact]
    public void Backoff_is_5_10_20_30_then_60_seconds()
    {
        Assert.Equal(new[] { 5, 10, 20, 30, 60, 60, 60 }, Enumerable.Range(1, 7).Select(i => (int)SquadAutoJoin.RetryDelay(i).TotalSeconds));
        Assert.Equal(TimeSpan.FromSeconds(60), SquadAutoJoin.RetryDelay(1000));
        Assert.Equal("Waiting for your squad host… retrying in 30s", SquadAutoJoin.WaitingText(null, TimeSpan.FromSeconds(30)));
        Assert.Contains("retrying in 5s", SquadAutoJoin.WaitingText("the squad host isn't hosting right now (connection refused)", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Startup_needs_a_saved_pairing_auto_join_on_and_a_name()
    {
        Assert.True(SquadAutoJoin.ShouldStartOnStartup(paired: true, autoJoin: true, validName: true));
        Assert.False(SquadAutoJoin.ShouldStartOnStartup(paired: false, autoJoin: true, validName: true));
        Assert.False(SquadAutoJoin.ShouldStartOnStartup(paired: true, autoJoin: false, validName: true));
        Assert.False(SquadAutoJoin.ShouldStartOnStartup(paired: true, autoJoin: true, validName: false));
    }

    [Fact]
    public void Paired_session_ending_temporarily_rejoins_but_leaving_permanent_ends_and_one_room_sessions_do_not()
    {
        const string dropped = "the connection to the squad host broke; couldn't reconnect within 3 minutes";
        Assert.True(SquadAutoJoin.ShouldRejoinAfterEnd(true, dropped, endedPermanently: false, userLeft: false, paired: true, autoJoin: true, validName: true));
        Assert.False(SquadAutoJoin.ShouldRejoinAfterEnd(true, null, false, false, true, true, true));            // we left
        Assert.False(SquadAutoJoin.ShouldRejoinAfterEnd(true, dropped, false, userLeft: true, true, true, true)); // Leave pressed
        Assert.False(SquadAutoJoin.ShouldRejoinAfterEnd(true, "host said: nope", endedPermanently: true, false, true, true, true));
        Assert.False(SquadAutoJoin.ShouldRejoinAfterEnd(sessionWasPaired: false, dropped, false, false, true, true, true)); // one-room invite
        Assert.False(SquadAutoJoin.ShouldRejoinAfterEnd(true, dropped, false, false, true, autoJoin: false, true));
        Assert.False(SquadAutoJoin.ShouldRejoinAfterEnd(true, dropped, false, false, paired: false, true, true));  // un-paired
    }

    [Fact]
    public async Task Loop_retries_with_the_backoff_schedule_until_it_joins()
    {
        var delays = new ConcurrentQueue<TimeSpan>();
        int attempts = 0;
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new SquadAutoJoinLoop(_ => Task.FromResult(++attempts < 7 ? SquadJoinOutcome.Transient : SquadJoinOutcome.Joined),
            (d, _) => { delays.Enqueue(d); return Task.CompletedTask; });
        loop.Joined += () => joined.TrySetResult();
        loop.Start();
        await joined.Task.WaitAsync(T);
        await loop.Done.WaitAsync(T);
        Assert.Equal(7, attempts);
        Assert.Equal(new[] { 5, 10, 20, 30, 60, 60 }, delays.Select(d => (int)d.TotalSeconds));
        Assert.False(loop.IsRunning);
    }

    [Fact]
    public async Task Loop_stops_on_a_permanent_error()
    {
        int attempts = 0, delays = 0;
        SquadJoinOutcome? stopped = null;
        var done = new TaskCompletionSource<SquadJoinOutcome?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new SquadAutoJoinLoop(_ => Task.FromResult(++attempts == 2 ? SquadJoinOutcome.Permanent : SquadJoinOutcome.Transient),
            (_, _) => { delays++; return Task.CompletedTask; });
        loop.Stopped += o => { stopped = o; done.TrySetResult(o); };
        loop.Start();
        Assert.Equal(SquadJoinOutcome.Permanent, await done.Task.WaitAsync(T));
        await Task.Delay(100);
        Assert.Equal(2, attempts);
        Assert.Equal(1, delays);
        Assert.Equal(SquadJoinOutcome.Permanent, stopped);
        Assert.False(loop.IsRunning);
    }

    [Theory]
    [InlineData("leave")]
    [InlineData("auto-join off")]
    [InlineData("un-pair")]
    public async Task Loop_stops_while_waiting_on_leave_auto_join_off_or_unpair(string _)
    {
        int attempts = 0;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<SquadJoinOutcome?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new SquadAutoJoinLoop(_ => { attempts++; return Task.FromResult(SquadJoinOutcome.Transient); },
            (_, ct) => Task.Delay(Timeout.Infinite, ct));
        loop.Waiting += (_, _, _) => waiting.TrySetResult();
        loop.Stopped += o => stopped.TrySetResult(o);
        loop.Start();
        await waiting.Task.WaitAsync(T);
        Assert.True(loop.IsRunning);
        loop.Stop(); // Leave / AutoJoin off / Forget all stop the same loop
        Assert.Null(await stopped.Task.WaitAsync(T));
        await loop.Done.WaitAsync(T);
        await Task.Delay(100);
        Assert.Equal(1, attempts);
        Assert.False(loop.IsRunning);
    }

    [Fact]
    public async Task Manual_join_cancels_the_wait_and_the_loop_can_start_again_later()
    {
        int attempts = 0;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new SquadAutoJoinLoop(_ => Task.FromResult(++attempts == 1 ? SquadJoinOutcome.Transient : SquadJoinOutcome.Joined),
            (_, ct) => Task.Delay(Timeout.Infinite, ct));
        loop.Waiting += (_, _, _) => waiting.TrySetResult();
        loop.Start();
        await waiting.Task.WaitAsync(T);
        loop.Stop(); // manual Join cancels the pending retry
        await loop.Done.WaitAsync(T);
        Assert.Equal(1, attempts);

        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        loop.Joined += () => joined.TrySetResult();
        loop.Start(); // e.g. next startup
        await joined.Task.WaitAsync(T);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task Waiting_reports_the_failure_count_and_delay()
    {
        var seen = new ConcurrentQueue<(int, string?, int)>();
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new SquadAutoJoinLoop(_ => Task.FromResult(SquadJoinOutcome.Transient), (_, _) => Task.CompletedTask) { LastFailure = "timed out" };
        loop.Waiting += (n, why, d) => { seen.Enqueue((n, why, (int)d.TotalSeconds)); if (n == 3) third.TrySetResult(); };
        loop.Start();
        await third.Task.WaitAsync(T);
        loop.Stop();
        await loop.Done.WaitAsync(T);
        Assert.Equal(new[] { (1, "timed out", 5), (2, "timed out", 10), (3, "timed out", 20) }, seen.Take(3).Select(x => (x.Item1, x.Item2!, x.Item3)));
    }
}

public class SquadAutoJoinStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "squad-autojoin-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_dir, "squad.json");
    private static string P(string s) => "enc:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(new string(s.Reverse().ToArray())));
    private static string U(string s) => s.StartsWith("enc:") ? new string(Encoding.UTF8.GetString(Convert.FromBase64String(s[4..])).Reverse().ToArray()) : throw new System.Security.Cryptography.CryptographicException("bad");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Older_settings_without_autoJoin_default_to_on_when_paired()
    {
        Directory.CreateDirectory(_dir);
        var key = SquadWire.NewAccessKey();
        var old = new Dictionary<string, object?>
        {
            ["version"] = 1, ["name"] = "Guest", ["showMarkers"] = true, ["host"] = "host.example.test", ["port"] = 52487,
            ["fingerprint"] = new string('C', 64), ["accessKey"] = P(key), ["profileId"] = "p1", ["profileName"] = "Guest", ["canHost"] = false,
        };
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(old));
        var s = new SquadPairingStore(File, P, U);
        Assert.NotNull(s.Account);
        Assert.True(s.AutoJoin);
        Assert.True(SquadAutoJoin.ShouldStartOnStartup(s.Account != null, s.AutoJoin, SquadWire.ValidName(s.Name)));
    }

    [Fact]
    public void AutoJoin_off_persists_and_forget_keeps_it()
    {
        var s1 = new SquadPairingStore(File, P, U) { Name = "Guest", AutoJoin = false };
        s1.SetAccount(new SquadAccount("host.example.test", 52487, new string('C', 64), SquadWire.NewAccessKey(), new SquadProfile("p1", "Guest", null, false)));
        s1.Save();
        var s2 = new SquadPairingStore(File, P, U);
        Assert.False(s2.AutoJoin);
        s2.AutoJoin = true; s2.Save();
        Assert.True(new SquadPairingStore(File, P, U).AutoJoin);
        s2.AutoJoin = false; s2.Save();
        s2.Forget();
        var s3 = new SquadPairingStore(File, P, U);
        Assert.Null(s3.Account);
        Assert.False(s3.AutoJoin);
    }
}
