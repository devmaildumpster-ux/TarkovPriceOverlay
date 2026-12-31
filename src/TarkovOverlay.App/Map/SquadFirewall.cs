using System.ComponentModel;
using System.Diagnostics;

namespace TarkovOverlay.App.Map;

/// <summary>
/// 1.9.2: checks and optionally creates a Windows Defender Firewall inbound TCP allow rule for built-in squad hosting.
/// Checking needs no admin privileges; adding the rule prompts via UAC (runas).
/// </summary>
internal static class SquadFirewall
{
    public const string RuleName = "Tarkov Price Overlay Squad Host";

    public sealed record FirewallStatus(bool RulePresent, string Message);

    /// <summary>Checks whether the inbound firewall rule already exists (non-elevated).</summary>
    public static async Task<FirewallStatus> CheckRuleAsync(int port, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{RuleName}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return new FirewallStatus(false, "Couldn't check Windows Firewall.");
            var output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            if (p.ExitCode == 0 && output.Contains(RuleName, StringComparison.OrdinalIgnoreCase))
            {
                bool portMatches = output.Contains(port.ToString(), StringComparison.Ordinal);
                return portMatches
                    ? new FirewallStatus(true, $"Windows Firewall rule active for TCP {port}.")
                    : new FirewallStatus(false, $"Windows Firewall rule exists for a different port. Click \"Allow in Firewall\" to update it to TCP {port}.");
            }
            return new FirewallStatus(false, $"Windows Firewall may block incoming connections on TCP {port}. Click \"Allow in Firewall\" (asks for admin permission) or accept Windows' firewall prompt.");
        }
        catch
        {
            return new FirewallStatus(false, $"Ensure Windows Firewall allows incoming TCP {port} for this app.");
        }
    }

    /// <summary>Prompts for UAC elevation to add/update the inbound TCP allow rule for the current executable.</summary>
    public static async Task<(bool Succeeded, string Message)> AllowInboundTcpAsync(int port, CancellationToken ct)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            return (false, "Couldn't determine the application path for Windows Firewall.");

        // Remove any previous rule with our name, then add the rule for the chosen port and exe.
        var cmd = $"/c netsh advfirewall firewall delete rule name=\"{RuleName}\" >nul 2>&1 & netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow program=\"{exe}\" protocol=TCP localport={port} profile=private,public enable=yes";
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", cmd)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p == null) return (false, "Couldn't start the Windows Firewall helper.");
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return p.ExitCode == 0
                ? (true, $"Windows Firewall rule added for TCP {port}.")
                : (false, "Windows Firewall rule could not be added (check admin permission).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED (user declined UAC)
        {
            return (false, "Windows Firewall prompt was cancelled.");
        }
        catch
        {
            return (false, "Couldn't add the Windows Firewall rule. Allow this app in Windows Defender Firewall manually.");
        }
    }
}
