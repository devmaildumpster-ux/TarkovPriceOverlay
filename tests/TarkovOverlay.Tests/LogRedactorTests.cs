using Xunit;
using TarkovOverlay.Core;
using TarkovOverlay.Maps.Squad;

namespace TarkovOverlay.Tests;

public class LogRedactorTests
{
    private static readonly LogRedactor.Context C = new(
        @"C:\Users\Alice Smith", "Alice Smith", "GAMING-PC",
        @"Q:\Moved\PersonalDocs", new[] { @"Q:\CloudSync" }, AppVersion: "1.9.2.0");

    private static string Red(string s) => LogRedactor.Redact(s, C);

    [Theory]
    [InlineData(@"C:\Users\Alice Smith\AppData\Local\TarkovPriceOverlay", @"%USERPROFILE%\AppData\Local\TarkovPriceOverlay")]
    [InlineData(@"c:\users\alice smith\Documents\x.png", @"%USERPROFILE%\Documents\x.png")]
    [InlineData(@"C:/Users/Alice Smith/Documents/x.png", @"%USERPROFILE%/Documents/x.png")]
    [InlineData(@"\\?\C:\Users\Alice Smith\Desktop\x.png", @"%USERPROFILE%\Desktop\x.png")]
    [InlineData(@"\\?\C:\Users\Bob\Desktop\x.png", @"%USERPROFILE%\Desktop\x.png")]
    [InlineData(@"\\.\C:\Users\Bob\x", @"%USERPROFILE%\x")]
    [InlineData(@"D:\Users\Bob", @"%USERPROFILE%")]
    [InlineData(@"Access to 'C:\Users\Bob' is denied.", @"Access to '%USERPROFILE%' is denied.")]
    [InlineData(@"Could not find C:\Users\Bob.", @"Could not find %USERPROFILE%.")]
    [InlineData(@"C:\Users\Bob Jones\Documents\x", @"%USERPROFILE%\Documents\x")]
    [InlineData(@"C:\\Users\\Bob\\AppData\\Local", @"%USERPROFILE%\\AppData\\Local")]
    [InlineData(@"\\\\?\\C:\\Users\\Bob\\AppData", @"%USERPROFILE%\\AppData")]
    [InlineData(@"file:///C:/Users/Bob/x.png", @"%USERPROFILE%/x.png")]
    [InlineData(@"D:\Documents\Escape from Tarkov\Screenshots", @"%USERPROFILE%\Documents\Escape from Tarkov\Screenshots")]
    [InlineData(@"\\?\D:\Documents\Escape from Tarkov", @"%USERPROFILE%\Documents\Escape from Tarkov")]
    [InlineData(@"D:\OneDrive\Documents\x", @"%USERPROFILE%\OneDrive\Documents\x")]
    [InlineData(@"D:\OneDrive\Pictures\x", @"%USERPROFILE%\OneDrive\Pictures\x")]
    [InlineData(@"C:\Users\Bob\OneDrive - Example Company\Documents\x", @"%USERPROFILE%\OneDrive\Documents\x")]
    [InlineData(@"Q:\Moved\PersonalDocs\x", @"%USERPROFILE%\Documents\x")]
    [InlineData(@"Q:/CloudSync/x", @"%USERPROFILE%/OneDrive/x")]
    [InlineData(@"\\NASBOX\Shared\Documents\x", @"%USERPROFILE%\Documents\x")]
    [InlineData(@"\\?\UNC\NASBOX\Shared\OneDrive\x", @"%USERPROFILE%\OneDrive\x")]
    [InlineData(@"\\NASBOX\Shared\other\x", @"\\<host hidden>\other\x")]
    [InlineData(@"/home/bob/logs/x", @"%USERPROFILE%/logs/x")]
    [InlineData(@"C:\Users\Bob\x [custom] | D:\Documents\y [missing]", @"%USERPROFILE%\x [custom] | %USERPROFILE%\Documents\y [missing]")]
    public void Replaces_personal_folders(string input, string expected) => Assert.Equal(expected, Red(input));

    [Fact]
    public void Removes_machine_name_and_username_anywhere()
    {
        var s = Red("PC=gaming-pc; user Alice Smith; file Alice Smith_1.txt; domain\\ALICE SMITH");
        Assert.DoesNotContain("GAMING-PC", s, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Alice Smith", s, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<machine hidden>", s);
        Assert.Contains("<user hidden>", s);
    }

    [Fact]
    public void Identity_removal_keeps_larger_words_and_placeholders()
    {
        var c = new LogRedactor.Context(@"C:\Users\user", "user", "hidden");
        Assert.Equal("superuser %USERPROFILE%\\x <user hidden>", LogRedactor.Redact(@"superuser C:\Users\user\x user", c));
    }

    [Theory]
    [InlineData("connected to 192.168.50.20", "connected to <ip hidden>")]
    [InlineData("public 8.8.8.8.", "public <ip hidden>.")]
    [InlineData("server 203.0.113.9:52487 refused", "server <ip hidden>:52487 refused")]
    [InlineData("http://198.51.100.7/api", "http://<ip hidden>/api")]
    [InlineData("loopback 127.0.0.1 and 0.0.0.0", "loopback <ip hidden> and <ip hidden>")]
    [InlineData("ip=10.1.2.0", "ip=<ip hidden>")]
    [InlineData("IP address: 1.9.2.0", "IP address: <ip hidden>")]
    [InlineData("remote 192.168.1.0", "remote <ip hidden>")]
    [InlineData("host 2001:db8:85a3::8a2e:370:7334", "host <ip hidden>")]
    [InlineData("host 2001:0db8:0000:0000:0000:ff00:0042:8329", "host <ip hidden>")]
    [InlineData("http://[2001:db8::1]:4000/x", "http://[<ip hidden>]:4000/x")]
    [InlineData("link fe80::1234:5678%12", "link <ip hidden>")]
    [InlineData("loopback ::1", "loopback <ip hidden>")]
    [InlineData("mapped ::ffff:192.0.2.128", "mapped <ip hidden>")]
    [InlineData("address fd12:3456::1.", "address <ip hidden>.")]
    public void Removes_ip_addresses(string input, string expected) => Assert.Equal(expected, Red(input));

    [Theory]
    [InlineData("start v1.9.2.0 · hotkey none")]
    [InlineData("1.9.2.0")]
    [InlineData("version 1.8.4.3")]
    [InlineData("Version=8.0.11.0")]
    [InlineData("FileVersion: 10.0.19041.3636")]
    [InlineData("game version 0.16.8.1")]
    [InlineData("updater: started (pid 123) for 1.9.2.3 → 1.9.2.4")]
    [InlineData("updater: applying 1.8.4.1 → 1.9.1.0: 12 files")]
    [InlineData("update: now running 1.9.2-beta.4 (updated from 1.9.2-beta.3)")]
    [InlineData("2026-12-31 20:19:00.123 shutdown: dispatcher stopped")]
    [InlineData("[2026-12-31T20:19:00.1234567-05:00] unexpected error")]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\EscapeFromTarkov\Logs")]
    [InlineData(@"D:\Battlestate Games\EFT\EscapeFromTarkov.exe")]
    [InlineData(@"%LOCALAPPDATA%\TarkovPriceOverlay\logs\overlay.log")]
    [InlineData("https://github.com/devmaildumpster-ux/TarkovPriceOverlay/releases/download/v1.9.2-beta.4/TarkovPriceOverlay-win-x64.zip")]
    [InlineData("TarkovPriceOverlay-mapgen-runtime-win-x64-v1.zip")]
    [InlineData("   at TarkovOverlay.Maps.Local.Generator.TarkovInstallDetector.Detect()")]
    [InlineData("   at TarkovOverlay.App.Map.MapFeature+<>c__DisplayClass120_0.<Start>b__0()")]
    [InlineData("System.IO.FileNotFoundException: Could not find file 'prices.json'.")]
    [InlineData("map: position fix x=120.5 z=-34.25 yaw=90 raid=InRaid")]
    [InlineData("map: rendered customs/default 2048×2048 from sharedassets476_assets_41.png")]
    [InlineData("TarkovTracker sync (tarkovtracker.org, pve): 42 tasks, 3 changed")]
    [InlineData("mode PVP and PVE; squad host: listening")]
    [InlineData("bounds 1920x1080, monitor 1, DPI 1.25")]
    [InlineData("the squad host closed the connection")]
    public void Preserves_normal_diagnostic_messages(string input) => Assert.Equal(input, Red(input));

    [Theory]
    [InlineData("lootdesk-direct://192.0.2.10:52487/1/abc/def")]
    [InlineData("lootdesk-squad://host.example.test:52487/1/abc/def")]
    [InlineData("LOOTDESK-SQUAD://[2001:db8::1]:52487/1/abc/def")]
    [InlineData("lootdesk-direct%3A%2F%2Fhost.example.test%3A52487%2F1%2Fabc")]
    public void Removes_invite_uris(string invite) => Assert.Equal("received <invite hidden> now", Red("received " + invite + " now"));

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("A1B2C3D4E5F60718293A4B5C6D7E8F90A1B2C3D4E5F60718293A4B5C6D7E8F90")]
    [InlineData("q8Zr7Lm2+Vx9/Kp4Ts6Wn1Bc5Hy3Jd0Fg8Ua2Ei7Ro4=")]
    [InlineData("q8Zr7Lm2Xv9Kp4Ts6Wn1Bc5Hy3Jd0Fg8Ua2Ei7Ro")]
    [InlineData("q8Zr7Lm2_Xv9-Kp4Ts6Wn1Bc5Hy3Jd0Fg8Ua2Ei7Ro")]
    [InlineData("PVE_0123456789abcdef01")]
    [InlineData("PVP_short123")]
    [InlineData("SZN_abc123xyz")]
    [InlineData("123e4567-e89b-12d3-a456-426614174000")]
    [InlineData("AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99")]
    public void Removes_keys_and_tokens(string secret)
    {
        var result = Red("value " + secret + " end");
        Assert.DoesNotContain(secret, result);
        Assert.Contains("<secret hidden>", result);
        Assert.EndsWith(" end", result);
    }

    [Theory]
    [InlineData("Authorization: Bearer abcdef123456", "abcdef123456")]
    [InlineData("TrackerToken=custom-short", "custom-short")]
    [InlineData("{\"trackerToken\":\"custom value\"}", "custom")]
    [InlineData("request /progress?access_key=xyz123&x=1", "xyz123")]
    [InlineData("profileId=5f00abcd", "5f00abcd")]
    [InlineData("https://someone:password123@example.test/x", "password123")]
    public void Removes_labeled_credentials(string input, string secret)
    {
        var result = Red(input);
        Assert.DoesNotContain(secret, result);
        Assert.Contains("<secret hidden>", result);
    }

    [Fact]
    public void Removes_email_addresses()
    {
        Assert.Equal("from <email hidden> to <email hidden>", Red("from player.one+tag@example.com to other@mail.example.org"));
    }

    [Fact]
    public void Removes_remembered_values()
    {
        LogRedactor.Remember("legacytrackervalue");
        LogRedactor.Remember("squad.example.test", host: true);
        Assert.Equal("<secret hidden> at <host hidden>", LogRedactor.Redact("legacytrackervalue at squad.example.test"));
    }

    [Fact]
    public void Uses_current_environment_and_is_idempotent()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.False(string.IsNullOrEmpty(profile));
        var input = $"file {Path.Combine(profile, "test.txt")} on {Environment.MachineName} by {Environment.UserName}; 192.168.4.5";
        var once = LogRedactor.Redact(input);
        Assert.DoesNotContain(profile, once, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("192.168.4.5", once);
        Assert.Contains("%USERPROFILE%", once);
        Assert.Equal(once, LogRedactor.Redact(once));
    }

    [Fact]
    public void Handles_empty_and_multiline_messages()
    {
        Assert.Equal("", LogRedactor.Redact(null));
        Assert.Equal("", LogRedactor.Redact(""));
        Assert.Equal("%USERPROFILE%\\a\n   at Test.Run()\n<ip hidden>", Red("D:\\Users\\Bob\\a\n   at Test.Run()\n192.168.0.8"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Squad_invite_display_has_no_port_or_fingerprint(bool direct)
    {
        var token = new string('A', 64);
        var fingerprint = new string('B', 58) + "CDEF12";
        var uri = SquadInvite.Format(direct, "192.0.2.10", 52487, token, fingerprint);
        Assert.True(SquadInvite.TryParse(uri, out var invite));
        foreach (var text in new[] { invite!.Redacted, invite.ToString(), LogRedactor.Redact(invite.Redacted) })
        {
            Assert.DoesNotContain("52487", text);
            Assert.DoesNotContain("CDEF12", text);
            Assert.DoesNotContain("192.0.2.10", text);
            Assert.DoesNotContain(token, text);
        }
    }

    [Fact]
    public void Host_errors_are_redacted_before_truncation()
    {
        var secret = new string('a', 64);
        var text = SquadPairing.SafeText(new string('x', 5) + " 192.0.2.10 2001:db8::2 player@example.com " + secret);
        Assert.DoesNotContain("192.0.2.10", text);
        Assert.DoesNotContain("2001:db8::2", text);
        Assert.DoesNotContain("player@example.com", text);
        Assert.DoesNotContain(secret, text);

        var cut = SquadPairing.SafeText(new string(' ', 0) + string.Join(" ", Enumerable.Repeat("word", 22)) + " " + secret);
        Assert.DoesNotContain("aaaa", cut);
        Assert.True(cut.Length <= 121);
        Assert.Equal("error", SquadPairing.SafeText(null));
        Assert.Equal("room is full", SquadPairing.SafeText("room is full"));
    }
}
