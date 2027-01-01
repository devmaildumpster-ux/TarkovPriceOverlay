using System.Text.Json;

namespace TarkovOverlay.Maps.Squad;

/// <summary>A saved pairing (everything needed to Join later). The access key is the credential.</summary>
public sealed record SquadAccount(string Host, int Port, string Fingerprint, string AccessKey, SquadProfile Profile);

/// <summary>Pair started but not confirmed yet: kept so a retry re-uses the same access key.</summary>
public sealed record SquadPending(string Invite, string Name, string AccessKey);

/// <summary>
/// 1.8.0: squad.json under the map folder. Secrets (access key, pending invite) go through <c>protect</c>/<c>unprotect</c>
/// (Windows DPAPI in the app, current user) and are never written in plain text.
/// </summary>
public sealed class SquadPairingStore
{
    private sealed class FileModel
    {
        public int Version { get; set; } = 1;
        public string? Name { get; set; }
        public bool ShowMarkers { get; set; } = true;
        /// <summary>Null in files written before this setting existed: treated as on.</summary>
        public bool? AutoJoin { get; set; }
        public string? PendingInvite { get; set; }
        public string? PendingName { get; set; }
        public string? PendingKey { get; set; }
        public string? Host { get; set; }
        public int Port { get; set; }
        public string? Fingerprint { get; set; }
        public string? AccessKey { get; set; }
        public string? ProfileId { get; set; }
        public string? ProfileName { get; set; }
        public string? SquadName { get; set; }
        public bool CanHost { get; set; }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _file;
    private readonly Func<string, string> _protect, _unprotect;
    private FileModel _m = new();

    public SquadPairingStore(string file, Func<string, string> protect, Func<string, string> unprotect)
    {
        _file = file; _protect = protect; _unprotect = unprotect;
        Load();
    }

    public string? Name { get => _m.Name; set { _m.Name = value; } }
    public bool ShowMarkers { get => _m.ShowMarkers; set { _m.ShowMarkers = value; } }
    /// <summary>Rejoin the saved pairing automatically on startup (and after a dropped paired session). Default on.</summary>
    public bool AutoJoin { get => _m.AutoJoin ?? true; set { _m.AutoJoin = value; } }

    public SquadAccount? Account
    {
        get
        {
            TarkovOverlay.Core.LogRedactor.Remember(_m.Host, host: true);
            return GetAccount();
        }
    }

    private SquadAccount? GetAccount() =>
        _m.Host != null && _m.Fingerprint != null && Unprotect(_m.AccessKey) is { } key && _m.ProfileName != null
            ? new SquadAccount(_m.Host, _m.Port, _m.Fingerprint, key, new SquadProfile(_m.ProfileId ?? "", _m.ProfileName, _m.SquadName, _m.CanHost))
            : null;

    public SquadPending? Pending =>
        Unprotect(_m.PendingInvite) is { } inv && Unprotect(_m.PendingKey) is { } key && _m.PendingName != null ? new SquadPending(inv, _m.PendingName, key) : null;

    public void SetPending(SquadPending? p)
    {
        _m.PendingInvite = p == null ? null : _protect(p.Invite);
        _m.PendingKey = p == null ? null : _protect(p.AccessKey);
        _m.PendingName = p?.Name;
        Save();
    }

    /// <summary>Pairing confirmed: replaces the pending entry with the account.</summary>
    public void SetAccount(SquadAccount? a)
    {
        TarkovOverlay.Core.LogRedactor.Remember(a?.Host, host: true);
        _m.Host = a?.Host; _m.Port = a?.Port ?? 0; _m.Fingerprint = a?.Fingerprint;
        _m.AccessKey = a == null ? null : _protect(a.AccessKey);
        _m.ProfileId = a?.Profile.Id; _m.ProfileName = a?.Profile.Name; _m.SquadName = a?.Profile.SquadName; _m.CanHost = a?.Profile.CanHost ?? false;
        if (a != null) { _m.PendingInvite = null; _m.PendingKey = null; _m.PendingName = null; }
        Save();
    }

    public void Forget() { var name = _m.Name; var show = _m.ShowMarkers; var auto = _m.AutoJoin; _m = new FileModel { Name = name, ShowMarkers = show, AutoJoin = auto }; Save(); }

    private string? Unprotect(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try { return _unprotect(s); } catch (Exception ex) when (ex is FormatException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    private void Load()
    {
        try { if (File.Exists(_file)) _m = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(_file), Json) ?? new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { _m = new(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_m, Json));
        File.Move(tmp, _file, overwrite: true);
    }
}
