// Auto-reconnect adapted from traecneh/TarkovLootDesk, used with the author's permission
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TarkovOverlay.Core;

namespace TarkovOverlay.Maps.Squad;

/// <summary>A squad failure with a message that is safe to show and log (no addresses or secrets).</summary>
public sealed class SquadException : Exception
{
    public SquadException(string message, Exception? inner = null, bool permanent = false) : base(message, inner) { Permanent = permanent; }
    /// <summary>Retrying won't help (for example, the host's certificate doesn't match).</summary>
    public bool Permanent { get; }
}

/// <summary>
/// 1.8.0: one outbound TLS connection to a squad host. The host's certificate is accepted only when its SHA-256
/// matches the invite fingerprint (certificate pinning); nothing secret is sent before that check passes.
/// Outbound only — the joining player never listens on a port.
/// </summary>
public sealed class SquadConnection : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private SquadConnection(TcpClient tcp, SslStream ssl) { _tcp = tcp; _ssl = ssl; }

    public DateTimeOffset LastSent { get; private set; } = DateTimeOffset.UtcNow;

    /// <summary>Upper-case hex SHA-256 of a certificate's DER bytes, the form invites carry.</summary>
    public static string Fingerprint(X509Certificate cert) => Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()));

    public static bool FingerprintMatches(X509Certificate? cert, string expected) =>
        cert != null && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(Fingerprint(cert)), System.Text.Encoding.ASCII.GetBytes(expected.ToUpperInvariant()));

    public static async Task<SquadConnection> ConnectAsync(string host, int port, string fingerprint, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            try { await tcp.ConnectAsync(host, port, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SquadException("couldn't reach the squad host (timed out) — is it hosting, and is its port forwarded?"); }
            catch (SocketException ex) { throw new SquadException(ex.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "the squad host isn't hosting right now (connection refused)",
                SocketError.HostNotFound or SocketError.NoData => "the squad host's address couldn't be found",
                SocketError.TimedOut => "couldn't reach the squad host (timed out) — is its port forwarded?",
                _ => $"couldn't reach the squad host ({ex.SocketErrorCode})",
            }, ex); }

            bool pinned = false, mismatch = false;
            var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, cert, _, _) =>
            {
                // The host uses a self-signed certificate: chain and name errors are expected. The pin is what we trust.
                pinned = FingerprintMatches(cert, fingerprint);
                mismatch = !pinned;
                return pinned;
            });
            try
            {
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                }, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                ssl.Dispose();
                throw new SquadException(pinned || ex is OperationCanceledException
                    ? "secure connection to the squad host failed"
                    : "the squad host's certificate doesn't match the invite — ask for a fresh invite", ex, permanent: mismatch);
            }
            if (!pinned) { ssl.Dispose(); throw new SquadException("the squad host's certificate doesn't match the invite", permanent: true); }
            return new SquadConnection(tcp, ssl);
        }
        catch { tcp.Dispose(); throw; }
    }

    public async Task SendAsync(string json, CancellationToken ct)
    {
        var frame = SquadWire.Frame(json);
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _ssl.WriteAsync(frame, ct).ConfigureAwait(false);
            await _ssl.FlushAsync(ct).ConfigureAwait(false);
            LastSent = DateTimeOffset.UtcNow;
        }
        finally { _sendLock.Release(); }
    }

    /// <summary>Next host message, or null when the host closed the connection.</summary>
    public async Task<SquadHostMessage?> ReceiveAsync(CancellationToken ct)
    {
        var json = await SquadWire.ReadFrameAsync(_ssl, ct).ConfigureAwait(false);
        return json == null ? null : SquadWire.Parse(json);
    }

    private int _disposed;
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        try { _ssl.Dispose(); } catch { }
        try { _tcp.Dispose(); } catch { }
        _sendLock.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>1.8.0: the one-time pairing handshake.</summary>
public static class SquadPairing
{
    /// <summary>Connects with a lootdesk-direct invite, sends "pair" and waits for "paired". The caller saves the access key first.</summary>
    public static async Task<SquadAccount> PairAsync(SquadInvite invite, string name, string accessKey, TimeSpan timeout, CancellationToken ct)
    {
        if (!invite.Direct) throw new SquadException("that's a one-room invite — use Join for it, or ask for a lootdesk-direct pairing invite");
        if (!SquadWire.ValidName(name)) throw new SquadException("pick a display name (1–24 characters)");
        await using var c = await SquadConnection.ConnectAsync(invite.Host, invite.Port, invite.Fingerprint, timeout, ct).ConfigureAwait(false);
        await c.SendAsync(SquadWire.Pair(name, invite.Token, accessKey), ct).ConfigureAwait(false);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var msg = await c.ReceiveAsync(cts.Token).ConfigureAwait(false)
                          ?? throw new SquadException("the squad host closed the connection before confirming the pairing");
                switch (msg)
                {
                    case SquadPaired p: return new SquadAccount(invite.Host, invite.Port, invite.Fingerprint, accessKey, p.Profile);
                    case SquadError e: throw new SquadException("host said: " + SafeText(e.Message));
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SquadException("the squad host didn't answer the pairing request"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { throw new SquadException("pairing failed: the connection broke", ex); }
    }

    /// <summary>Host error text redacted and trimmed to something safe to show in one line.</summary>
    public static string SafeText(string? s)
    {
        // Redact before truncating so a cut cannot leave part of a secret behind.
        var separated = new string((s ?? "").Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        var t = LogRedactor.Redact(separated).Trim();
        return t.Length > 120 ? t[..120] + "…" : t.Length == 0 ? "error" : t;
    }
}
