using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace TarkovOverlay.Core;

/// <summary>Removes personal information and secrets before anything is written to a log file.</summary>
public static class LogRedactor
{
    internal sealed record Context(
        string? UserProfile,
        string? UserName,
        string? MachineName,
        string? Documents = null,
        string[]? OneDrive = null,
        string? Domain = null,
        string? AppVersion = null);

    private const string Fallback = "[log message omitted: privacy redaction failed]";
    private const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static Regex R(string pattern, bool ignoreCase = true) =>
        new(pattern, ignoreCase ? Opt : RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500));

    private const string S = @"(?:\\{1,4}|/)";
    private const string Prefix = @"(?:file:/{2,3}|(?:\\{2,4}|/{2})[?.](?:\\{1,2}|/)|\\\?\?\\)";
    private const string Drive = @"(?<![A-Za-z0-9_])(?:" + Prefix + @")?[A-Z]:" + S;
    private const string Unc = @"(?<![A-Za-z0-9_:\\/])(?:\\{2,4}|/{2})(?:\?(?:\\{1,2}|/)UNC" + S + @")?[^\\/\s""<>|:;,()\[\]]+" + S + @"[^\\/\s""<>|:;,()\[\]]+" + S;
    private const string Folder = @"(?:OneDrive(?:\s*-\s*[^\\/\r\n""<>|,;()\[\]]+)?|My Documents|Documents)";
    private const string End = @"(?=$|[\\/\s""'<>|,;:)\]\}]|\.(?:\s|$))";

    private static readonly Regex Invites = R(@"lootdesk-(?:direct|squad)(?:://|%3a%2f%2f)(?:<host hidden>[^\s""']*|[^\s""'<>]+)");
    private static readonly Regex Tracker = R(@"(?<![A-Za-z0-9_])(?:PVP|PVE|SZN)_[A-Za-z0-9][A-Za-z0-9_\-+/=.]{3,}");
    private static readonly Regex Bearer = R(@"\b(?<kind>Bearer|Basic)\s+(?<value>[A-Za-z0-9._~+/=\-]{6,})");
    private static readonly Regex Labeled = R(
        @"(?<label>(?<![A-Za-z0-9])(?:tracker[_-]?token|tarkovtracker[_-]?token|access[_-]?token|refresh[_-]?token|api[_-]?key|access[_-]?key|private[_-]?key|client[_-]?secret|token|secret|password|authorization|profile[_-]?id|account[_-]?id)(?![A-Za-z0-9])|TrackerToken|AccessKey|ApiKey|ProfileId|AccountId)" +
        @"(?<sep>\\?[""']?\s*[:=]\s*\\?[""']?)(?<value>(?:Bearer\s+)?<[^>\r\n]*hidden>|[^""'\s,;&|}\]\\]+)");
    private static readonly Regex UrlCredentials = R(@"(?<scheme>\b[a-z][a-z0-9+.\-]*://)[^/\s:@]+:[^/\s@]+@");
    private static readonly Regex Email = R(@"[\p{L}\p{N}._%+\-]+@(?:[\p{L}\p{N}\-]+\.)+\p{L}{2,}");
    private static readonly Regex Jwt = R(@"\beyJ[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+\.[A-Za-z0-9_\-]+", false);
    private static readonly Regex KnownTokens = R(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|sk-[A-Za-z0-9_\-]{20,})\b", false);

    private static readonly Regex UserPaths = R(
        @"(?:" + Drive + @"|" + Unc + @")Users" + S +
        @"(?:[^\\/\r\n""<>|:;,|?*]+?(?=" + S + @"(?:AppData|Documents|My Documents|Desktop|OneDrive|Downloads|Pictures|Saved Games|Music|Videos|Favorites|Links|Local Settings|Contacts|Searches)(?=[\\/]|$|[\s""']))" +
        @"|[^\s\\/""<>|:;,\[\]()|?*]+)");
    private static readonly Regex UnixPaths = R(@"(?<![A-Za-z0-9_.:/])/(?:home|Users)/[^\s\\/""'<>|:;,\[\]()|]+", false);
    private static readonly Regex Redirected = R(
        @"(?:" + Drive + @"|" + Unc + @")(?:[^\\/\r\n""<>|:;,|?*]{1,100}" + S + @"){0,6}?" +
        @"(?<folder>" + Folder + @")" + End);
    private static readonly Regex BusinessOneDrive = R(@"(?<=%USERPROFILE%)(?<sep>[\\/]+)OneDrive\s*-\s*[^\\/\r\n""<>|,;()\[\]]+");
    private static readonly Regex UncShares = R(@"(?<!%USERPROFILE%)(?<![A-Za-z0-9_%:\\/])(?:\\{2}|\\{4})(?!\?|\.)[^\\/\s""<>|:;,()\[\]]+\\{1,4}[^\\/\s""<>|:;,()\[\]]+");

    private static readonly Regex Fingerprints = R(@"(?<![A-Fa-f0-9])(?:[A-Fa-f0-9]{2}[:-]){15,}[A-Fa-f0-9]{2}(?![A-Fa-f0-9])");
    private static readonly Regex Hex = R(@"(?<![A-Za-z0-9])(?:0x)?[A-Fa-f0-9]{32,}(?![A-Za-z0-9])");
    private static readonly Regex Uuid = R(@"(?<![A-Za-z0-9-])[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12}(?![A-Za-z0-9-])");
    private static readonly Regex Base64 = R(@"(?<![A-Za-z0-9+/_\-])[A-Za-z0-9+/_\-]{32,}={0,2}(?![A-Za-z0-9+/_\-=])", false);
    private static readonly Regex Ipv6Candidate = R(@"(?<![A-Za-z0-9_])(?:[A-Fa-f0-9]{0,4}:){2,}[A-Fa-f0-9:.]*(?:%[A-Za-z0-9_-]+)?");
    private static readonly Regex Ipv4 = R(@"(?<!\d)(?<!\d\.)\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}(?!\d|\.\d)", false);

    private static readonly Regex VersionContext = R(
        @"(?:\bv|\b(?:ver|version|versions|file\s*version|product\s*version|assembly\s*version|fileversion|productversion|assemblyversion|informationalversion|fromversion|toversion|build|runtime|release|sdk|windows|\.net|python|tesseract|ocr|game\s*version)" +
        @"[\s""']*(?:[:=]|\bis\b)?[\s""']*" +
        @"|\bversions?[\s:=]+[\w.\-]+(?:\s*(?:,|→|->|to)\s*[\w.\-]+)*\s*(?:,|→|->|to)\s*" +
        @"|\b(?:updater:\s*started\s*\(pid\s*\d+\)\s*for|updater:\s*(?:applying|applying update)|now running|updated from|update available:?|updating from|downloading update)\s*)" +
        @"(?:[\d.]+(?:-[A-Za-z0-9.\-]+)?\s*(?:→|->)\s*)?$", true);

    private static readonly Regex NetworkContext = R(
        @"(?:\b(?:ip|ipv4|ipv6|ip\s*address|address|addr|host|remote|server|gateway|lan|wan|endpoint)\b[\s""']*[:=]?\s*[\[""']*|://[^/\s]*)$", true);

    private static readonly Regex Placeholders = R(@"%USERPROFILE%|<(?:user|machine|ip|email|secret|invite|host) hidden>", false);

    private static readonly ConcurrentDictionary<string, string> Remembered = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<Context> Current = new(ReadEnvironment, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Remember a configured value (for example a saved TarkovTracker token or squad host) so it is always removed.</summary>
    public static void Remember(string? value, bool host = false)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var v = value.Trim();
        if (v.Length < (host ? 3 : 6)) return;
        if (host && !v.Contains('.') && !v.Contains(':')) return;
        if (Remembered.Count >= 256 && !Remembered.ContainsKey(v)) Remembered.Clear();
        Remembered[v] = host ? "<host hidden>" : "<secret hidden>";
    }

    public static string Redact(string? message)
    {
        if (string.IsNullOrEmpty(message)) return "";
        try
        {
            var result = Redact(message, Current.Value);
            // Apply remembered values again in case the first pass exposed them.
            return Protect(result, part => ReplaceRemembered(part));
        }
        catch (Exception)
        {
            return Fallback;
        }
    }

    internal static string Redact(string? message, Context c)
    {
        if (string.IsNullOrEmpty(message)) return "";
        try
        {
            var s = ReplaceRemembered(message);
            s = Invites.Replace(s, "<invite hidden>");
            s = Tracker.Replace(s, m =>
            {
                var value = m.Value.TrimEnd('.');
                return "<secret hidden>" + m.Value[value.Length..];
            });
            s = Bearer.Replace(s, m =>
            {
                var value = m.Groups["value"].Value;
                if (m.Groups["kind"].Value.Equals("Basic", StringComparison.OrdinalIgnoreCase) &&
                    !value.Any(char.IsDigit) && !value.EndsWith('=') && value.Length < 20)
                    return m.Value;
                return m.Groups["kind"].Value + " <secret hidden>";
            });
            s = Jwt.Replace(s, "<secret hidden>");
            s = KnownTokens.Replace(s, "<secret hidden>");
            s = Labeled.Replace(s, m =>
            {
                var value = m.Groups["value"].Value;
                if (value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("null", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("false", StringComparison.OrdinalIgnoreCase))
                    return m.Value;
                return m.Groups["label"].Value + m.Groups["sep"].Value + "<secret hidden>";
            });
            s = UrlCredentials.Replace(s, m => m.Groups["scheme"].Value + "<secret hidden>@");
            s = Email.Replace(s, "<email hidden>");

            // Redirected known folders can live outside the profile; replace the longest paths first.
            var known = new List<(string Path, string Replacement)>();
            AddKnown(known, c.UserProfile, "%USERPROFILE%");
            if (!Inside(c.Documents, c.UserProfile)) AddKnown(known, c.Documents, "%USERPROFILE%\\Documents");
            foreach (var od in c.OneDrive ?? Array.Empty<string>())
                if (!Inside(od, c.UserProfile)) AddKnown(known, od, "%USERPROFILE%\\OneDrive");

            foreach (var k in known.OrderByDescending(k => k.Path.Length))
            {
                var parts = k.Path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
                var body = string.Join(S, parts);
                bool unix = k.Path.StartsWith('/') && !k.Path.StartsWith("//", StringComparison.Ordinal);
                string pattern;
                if (unix)
                    pattern = @"(?<![A-Za-z0-9_:/])/" + body;
                else if (k.Path.StartsWith(@"\\", StringComparison.Ordinal) && !k.Path.StartsWith(@"\\?\", StringComparison.Ordinal))
                    pattern = @"(?<![A-Za-z0-9_:\\/])(?:\\{2,4}|/{2})(?:\?(?:\\{1,2}|/)UNC" + S + @")?" + body;
                else
                    pattern = @"(?<![A-Za-z0-9_])(?:" + Prefix + @")?" + body;
                pattern += @"(?=$|[\\/\s""'<>|,;:)\]\}.(]|\.(?:\s|$))";

                s = Regex.Replace(s, pattern, m =>
                {
                    int end = m.Index + m.Length;
                    char next = end < s.Length ? s[end] : '\0';
                    // Don't match C:\Users\Alice inside C:\Users\Alice.Other.
                    if (next == '.' && end + 1 < s.Length && !char.IsWhiteSpace(s[end + 1])) return m.Value;
                    return k.Replacement.Replace("\\", m.Value.Contains('/') && !m.Value.Contains('\\') ? "/" : "\\");
                }, k.Path.StartsWith('/') ? RegexOptions.CultureInvariant : Opt, TimeSpan.FromMilliseconds(500));
            }

            s = UserPaths.Replace(s, m =>
            {
                var value = m.Value;
                var trimmed = value;
                int quote = trimmed.IndexOf('\'');
                if (quote >= 0 && (quote == trimmed.Length - 1 || (m.Index > 0 && s[m.Index - 1] == '\'')))
                    trimmed = trimmed[..quote];
                trimmed = trimmed.TrimEnd('.', '!');
                return "%USERPROFILE%" + value[trimmed.Length..];
            });
            s = UnixPaths.Replace(s, "%USERPROFILE%");
            s = Redirected.Replace(s, m =>
            {
                var folder = m.Groups["folder"].Value;
                var name = folder.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) ? "OneDrive" : "Documents";
                var sep = m.Value.Contains('/') && !m.Value.Contains('\\') ? "/" : "\\";
                return "%USERPROFILE%" + sep + name;
            });
            s = BusinessOneDrive.Replace(s, m => m.Groups["sep"].Value + "OneDrive");
            s = UncShares.Replace(s, @"\\<host hidden>");

            s = Fingerprints.Replace(s, "<secret hidden>");
            s = RedactIpv6(s);
            var beforeIpv4 = s;
            s = Ipv4.Replace(s, m =>
            {
                var value = m.Value;
                if (value.Split('.').Any(p => int.Parse(p) > 255)) return value;
                int i = m.Index;
                int end = i + m.Length;
                var before = beforeIpv4[Math.Max(0, i - 120)..i];
                var after = beforeIpv4[end..Math.Min(beforeIpv4.Length, end + 12)];

                bool prefixedV = i > 0 && (beforeIpv4[i - 1] is 'v' or 'V') &&
                    (i == 1 || !char.IsLetterOrDigit(beforeIpv4[i - 2]));
                if (!prefixedV && i > 0 && (char.IsLetter(beforeIpv4[i - 1]) || beforeIpv4[i - 1] == '_'))
                {
                    // Keep identifiers such as build numbers attached to text, but remove obvious addresses.
                    return "<ip hidden>";
                }
                if (end < beforeIpv4.Length && char.IsLetter(beforeIpv4[end])) return "<ip hidden>";

                bool network = NetworkContext.IsMatch(before) ||
                    (after.Length > 1 && after[0] == ':' && char.IsDigit(after[1]));
                if (prefixedV && !network) return value;
                if (!network)
                {
                    if (VersionContext.IsMatch(before)) return value;
                    if (Regex.IsMatch(after, @"^-(?:beta|alpha|rc|preview)\b", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500))) return value;
                    if (!string.IsNullOrEmpty(c.AppVersion) && value == c.AppVersion) return value;
                }
                return "<ip hidden>";
            });

            s = Hex.Replace(s, "<secret hidden>");
            s = Uuid.Replace(s, "<secret hidden>");
            s = Base64.Replace(s, m =>
            {
                var value = m.Value;
                if (!value.Contains('/')) return LooksLikeSecret(value) ? "<secret hidden>" : value;

                // Standard base64 can contain '/'. Preserve ordinary URLs and paths by checking their segments.
                var segments = value.Split('/');
                bool padded = value.EndsWith('=');
                if ((padded || (!segments.Any(x => x.Length == 0) && segments.All(x => x.Length >= 2))) &&
                    LooksLikeSecret(value.Replace("/", "")) &&
                    (padded || IsMostlyRandom(value)))
                    return "<secret hidden>";
                return string.Join("/", segments.Select(x => LooksLikeSecret(x) ? "<secret hidden>" : x));
            });

            s = Protect(s, part => ReplaceIdentity(part, c.MachineName, "<machine hidden>"));
            s = Protect(s, part => ReplaceIdentity(part, c.UserName, "<user hidden>"));
            return s;
        }
        catch (Exception)
        {
            return Fallback;
        }
    }

    private static string Protect(string s, Func<string, string> f)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        int pos = 0;
        foreach (Match m in Placeholders.Matches(s))
        {
            sb.Append(f(s[pos..m.Index]));
            sb.Append(m.Value);
            pos = m.Index + m.Length;
        }
        sb.Append(f(s[pos..]));
        return sb.ToString();
    }

    private static string ReplaceRemembered(string s)
    {
        foreach (var kv in Remembered.OrderByDescending(k => k.Key.Length))
        {
            if (s.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
            {
                s = kv.Value == "<host hidden>"
                    ? Regex.Replace(s, @"(?<![\p{L}\p{N}])" + Regex.Escape(kv.Key) + @"(?![\p{L}\p{N}])", kv.Value, Opt, TimeSpan.FromMilliseconds(500))
                    : s.Replace(kv.Key, kv.Value, StringComparison.OrdinalIgnoreCase);
            }
        }
        return s;
    }

    private static string ReplaceIdentity(string s, string? identity, string replacement)
    {
        if (string.IsNullOrWhiteSpace(identity) || s.Length == 0) return s;
        identity = identity.Trim();
        if (!s.Contains(identity, StringComparison.OrdinalIgnoreCase)) return s;
        var pattern = @"(?:(?<=%[0-9A-Fa-f]{2})|(?<![\p{L}\p{N}]))" + Regex.Escape(identity) + @"(?![\p{L}\p{N}])";
        return Regex.Replace(s, pattern, replacement, Opt, TimeSpan.FromMilliseconds(500));
    }

    private static string RedactIpv6(string s) => Ipv6Candidate.Replace(s, m =>
    {
        var value = m.Value;
        var candidate = value;
        var trailing = "";
        while (candidate.Length > 0)
        {
            if (IsIpv6(candidate)) return "<ip hidden>" + trailing;
            char last = candidate[^1];
            if (last is '.' or ':')
            {
                // A single trailing colon may end the sentence. Keep "::".
                trailing = last + trailing;
                candidate = candidate[..^1];
                continue;
            }
            break;
        }
        return value;
    });

    private static bool IsIpv6(string value)
    {
        if (value.Count(ch => ch == ':') < 2) return false;
        var address = value;
        int zone = address.IndexOf('%');
        if (zone >= 0) address = address[..zone];
        return IPAddress.TryParse(address, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6;
    }

    private static int Class(char c) => char.IsDigit(c) ? 0 : char.IsUpper(c) ? 1 : char.IsLower(c) ? 2 : 3;

    private static double Transitions(string s)
    {
        if (s.Length < 2) return 0;
        int n = 0;
        for (int i = 1; i < s.Length; i++)
            if (Class(s[i]) != Class(s[i - 1])) n++;
        return (double)n / (s.Length - 1);
    }

    private static bool IsMostlyRandom(string s) => Transitions(s) >= 0.4 && s.Count(char.IsDigit) >= 3;

    private static bool LooksLikeSecret(string s)
    {
        var t = s.TrimEnd('=');
        if (t.Length < 32) return false;
        int digits = t.Count(char.IsDigit);
        int upper = t.Count(char.IsUpper);
        int lower = t.Count(char.IsLower);
        if (t.All(Uri.IsHexDigit)) return true;
        double ratio = Transitions(t);

        // Human-readable file names and identifiers are usually separated by hyphens, underscores or camel-case words.
        var words = t.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 3 &&
            words.All(w => w.All(char.IsLetter) || (w.Length <= 3 && w.Any(char.IsDigit))) &&
            words.Count(w => w.Length >= 3 && w.All(char.IsLetter)) >= words.Length - 2)
            return false;
        if (words.Length >= 3 && words.Count(w => w.Length >= 3 && w.All(char.IsLetter) &&
                (w.All(char.IsLower) || w.All(char.IsUpper) || (char.IsUpper(w[0]) && w.Skip(1).All(char.IsLower)))) >= words.Length - 1)
            return false;

        if (digits >= 2 && upper >= 2 && lower >= 2 && ratio >= 0.28) return true;
        if (t.Length >= 40 && digits >= 5 && (upper + lower) >= 10 && ratio >= 0.30) return true;
        if (s.EndsWith('=') && upper >= 4 && lower >= 4 && ratio >= 0.30) return true;
        if (t.Length >= 40 && upper >= 8 && lower >= 8 && ratio >= 0.45) return true;
        return false;
    }

    private static void AddKnown(List<(string Path, string Replacement)> list, string? path, string replacement)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var p = path.Trim().TrimEnd('\\', '/');
        if (p.Length < 3) return; // never replace a drive root or /
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) && p.Length > 4 && p[4] != 'U')
            p = p[4..];
        if (!list.Any(x => string.Equals(x.Path, p, StringComparison.OrdinalIgnoreCase)))
            list.Add((p, replacement));
    }

    private static bool Inside(string? child, string? parent)
    {
        if (string.IsNullOrWhiteSpace(child)) return true;
        if (string.IsNullOrWhiteSpace(parent)) return false;
        var a = child.Replace('/', '\\').TrimEnd('\\');
        var b = parent.Replace('/', '\\').TrimEnd('\\');
        return a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
               a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static Context ReadEnvironment()
    {
        static string? Try(Func<string?> f)
        {
            try { return f(); } catch { return null; }
        }
        var profile = Try(() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify));
        if (string.IsNullOrWhiteSpace(profile))
            profile = Try(() => Environment.GetEnvironmentVariable("USERPROFILE")) ?? Try(() => Environment.GetEnvironmentVariable("HOME"));
        var docs = Try(() => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify));
        var oneDrive = new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
            .Select(n => Try(() => Environment.GetEnvironmentVariable(n)))
            .Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var version = Try(() => typeof(LogRedactor).Assembly.GetName().Version?.ToString());
        return new Context(profile, Try(() => Environment.UserName), Try(() => Environment.MachineName), docs, oneDrive, null, version);
    }
}
