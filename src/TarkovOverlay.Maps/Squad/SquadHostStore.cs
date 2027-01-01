using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace TarkovOverlay.Maps.Squad;

/// <summary>Public info about a paired squadmate on this host (never carries the access key).</summary>
public sealed record SquadMemberInfo(string Id, string Name, DateTimeOffset PairedAt, DateTimeOffset? LastSeenAt);

/// <summary>
/// 1.9.2: persistent storage for built-in squad hosting — port, host ID, self-signed TLS certificate (PFX)
/// and paired squadmates' access keys. Secrets (PFX private key and member access keys) are encrypted via the
/// supplied protect/unprotect callbacks (Windows DPAPI in the app).
/// </summary>
public sealed class SquadHostStore
{
    private sealed class MemberEntry
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string AccessKey { get; set; } = ""; // protected
        public DateTimeOffset PairedAt { get; set; }
        public DateTimeOffset? LastSeenAt { get; set; }
    }

    private sealed class FileModel
    {
        public int Port { get; set; } = SquadInvite.DefaultPort;
        public string? SquadName { get; set; }
        public string? AddressOverride { get; set; }
        public string? HostId { get; set; }
        public string? CertPfx { get; set; } // base64 PFX, protected
        public string? CertFingerprint { get; set; }
        public List<MemberEntry> Members { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _file;
    private readonly Func<string, string> _protect, _unprotect;
    private FileModel _m = new();

    public SquadHostStore(string file, Func<string, string> protect, Func<string, string> unprotect)
    {
        _file = file; _protect = protect; _unprotect = unprotect;
        Load();
        if (string.IsNullOrWhiteSpace(_m.HostId))
        {
            _m.HostId = "host-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
            SaveLocked();
        }
    }

    public int Port
    {
        get { lock (_gate) return _m.Port is >= 1024 and <= 65535 ? _m.Port : SquadInvite.DefaultPort; }
        set
        {
            if (value is < 1024 or > 65535) throw new ArgumentOutOfRangeException(nameof(value), "Port must be between 1024 and 65535.");
            lock (_gate) { _m.Port = value; SaveLocked(); }
        }
    }

    public string? SquadName
    {
        get { lock (_gate) return _m.SquadName; }
        set { lock (_gate) { _m.SquadName = string.IsNullOrWhiteSpace(value) ? null : value.Trim(); SaveLocked(); } }
    }

    public string AddressOverride
    {
        get
        {
            lock (_gate)
            {
                TarkovOverlay.Core.LogRedactor.Remember(_m.AddressOverride, host: true);
                return _m.AddressOverride ?? "";
            }
        }
        set
        {
            lock (_gate)
            {
                _m.AddressOverride = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
                TarkovOverlay.Core.LogRedactor.Remember(_m.AddressOverride, host: true);
                SaveLocked();
            }
        }
    }

    public string HostId { get { lock (_gate) return _m.HostId!; } }

    public string? CertFingerprint { get { lock (_gate) return _m.CertFingerprint; } }

    public IReadOnlyList<SquadMemberInfo> Members
    {
        get
        {
            lock (_gate)
                return _m.Members.Select(x => new SquadMemberInfo(x.Id, x.Name, x.PairedAt, x.LastSeenAt)).ToList();
        }
    }

    /// <summary>Loads the persisted self-signed TLS certificate, or generates and saves one if missing or near expiry.</summary>
    public (X509Certificate2 Cert, string Fingerprint) EnsureCertificate()
    {
        lock (_gate)
        {
            if (Unprotect(_m.CertPfx) is { } b64)
            {
                try
                {
                    var pfx = Convert.FromBase64String(b64);
                    var cert = new X509Certificate2(pfx, "", X509KeyStorageFlags.Exportable);
                    if (cert.HasPrivateKey && cert.NotAfter > DateTimeOffset.UtcNow.AddDays(30))
                    {
                        var fp = SquadConnection.Fingerprint(cert);
                        if (_m.CertFingerprint != fp) { _m.CertFingerprint = fp; SaveLocked(); }
                        return (cert, fp);
                    }
                    cert.Dispose();
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException) { }
            }

            var created = CreateSelfSignedCertificate();
            var exported = created.Export(X509ContentType.Pfx, "");
            // Re-import so Schannel on Windows has a consistent key handle.
            created.Dispose();
            var loaded = new X509Certificate2(exported, "", X509KeyStorageFlags.Exportable);
            var fingerprint = SquadConnection.Fingerprint(loaded);
            _m.CertPfx = _protect(Convert.ToBase64String(exported));
            _m.CertFingerprint = fingerprint;
            SaveLocked();
            return (loaded, fingerprint);
        }
    }

    public static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=TarkovPriceOverlay Squad Host", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var now = DateTimeOffset.UtcNow;
        return req.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));
    }

    public SquadMemberInfo AddMember(string name, string accessKey)
    {
        var trimmed = name.Trim();
        var keyUpper = accessKey.ToUpperInvariant();
        lock (_gate)
        {
            // If this exact access key is already stored (e.g. pairing retry), return the existing entry.
            foreach (var existing in _m.Members)
            {
                if (Unprotect(existing.AccessKey) is { } k && SquadWire.ConstantTimeEquals(k, keyUpper))
                {
                    existing.Name = trimmed;
                    SaveLocked();
                    return new SquadMemberInfo(existing.Id, existing.Name, existing.PairedAt, existing.LastSeenAt);
                }
            }
            var entry = new MemberEntry
            {
                Id = "mem-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
                Name = trimmed,
                AccessKey = _protect(keyUpper),
                PairedAt = DateTimeOffset.UtcNow,
            };
            _m.Members.Add(entry);
            SaveLocked();
            return new SquadMemberInfo(entry.Id, entry.Name, entry.PairedAt, entry.LastSeenAt);
        }
    }

    /// <summary>Constant-time lookup of a paired member by their 64-char hex access key.</summary>
    public SquadMemberInfo? FindMemberByAccessKey(string accessKey)
    {
        if (!SquadWire.ValidHex64(accessKey)) return null;
        lock (_gate)
        {
            MemberEntry? matched = null;
            foreach (var entry in _m.Members)
            {
                var plain = Unprotect(entry.AccessKey);
                if (plain != null && SquadWire.ConstantTimeEquals(plain, accessKey))
                    matched = entry; // do not short-circuit
            }
            return matched == null ? null : new SquadMemberInfo(matched.Id, matched.Name, matched.PairedAt, matched.LastSeenAt);
        }
    }

    public void TouchMember(string memberId, string name)
    {
        lock (_gate)
        {
            var e = _m.Members.FirstOrDefault(x => x.Id == memberId);
            if (e == null) return;
            e.Name = name.Trim();
            e.LastSeenAt = DateTimeOffset.UtcNow;
            SaveLocked();
        }
    }

    public bool RevokeMember(string memberId)
    {
        lock (_gate)
        {
            int removed = _m.Members.RemoveAll(x => x.Id == memberId);
            if (removed > 0) SaveLocked();
            return removed > 0;
        }
    }

    private string? Unprotect(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try { return _unprotect(s); }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { return null; }
    }

    private void Load()
    {
        try { if (File.Exists(_file)) _m = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(_file), Json) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { _m = new(); }
    }

    private void SaveLocked()
    {
        var dir = Path.GetDirectoryName(_file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_m, Json));
        File.Move(tmp, _file, overwrite: true);
    }
}
