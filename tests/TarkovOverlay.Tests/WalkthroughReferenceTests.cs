using System.Text.RegularExpressions;
using TarkovOverlay.Core.Help;
using TarkovOverlay.Core.Settings;
using Xunit;

namespace TarkovOverlay.Tests;

/// <summary>
/// Keeps the first-run walkthrough in step with the app: every label and default hotkey a step lists must still exist.
/// If one of these fails after a UI change, update the step in src/TarkovOverlay.Core/Help/WalkthroughSteps.cs.
/// </summary>
public class WalkthroughReferenceTests
{
    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "TarkovOverlay.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }

    /// <summary>All app UI source, without the walkthrough itself (so a step can't vouch for its own labels).</summary>
    private static string UiSource()
    {
        var root = Path.Combine(RepoRoot(), "src");
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml")) && !Path.GetFileName(f).StartsWith("Walkthrough", StringComparison.Ordinal))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar));
        return string.Join("\n", files.Select(f => Regex.Replace(File.ReadAllText(f), @"^\s*//.*$", "", RegexOptions.Multiline)));
    }

    [Fact]
    public void EveryLabelAStepMentions_StillExistsInTheApp()
    {
        var src = UiSource();
        var missing = new List<string>();
        foreach (var step in WalkthroughSteps.All)
        {
            Assert.NotEmpty(step.UiLabels);
            foreach (var label in step.UiLabels)
                if (!HasLiteral(src, label))
                    missing.Add($"{step.Title}: \"{label}\"");
            if (step.HighlightText is { } h && !step.UiLabels.Contains(h) && !HasLiteral(src, h))
                missing.Add($"{step.Title}: highlight \"{h}\"");
            if (step.TargetLabel is { } tl && !src.Contains(tl, StringComparison.Ordinal) && !tl.StartsWith("Open ", StringComparison.Ordinal))
                missing.Add($"{step.Title}: button \"{tl}\"");
        }
        Assert.True(missing.Count == 0, "Walkthrough steps mention UI that no longer exists:\n" + string.Join("\n", missing));
    }

    /// <summary>A C# string literal whose text is the label, optionally followed by a space, colon or count suffix in the same literal.</summary>
    private static bool HasLiteral(string src, string label)
    {
        var l = Regex.Escape(label);
        const string Q = "\u0022";
        return Regex.IsMatch(src, Q + l + "(?:[ :][^\u0022\n]*)?" + Q) || Regex.IsMatch(src, Q + "[^\u0022\n]*" + l + Q);
    }

    [Fact]
    public void EveryDefaultHotkeyAStepMentions_IsStillADefault()
    {
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ControlsHelp.MainKey1.Replace(" (backtick)", ""),
            ControlsHelp.MainKey2.Replace(" (backtick)", ""),
            ControlsHelp.MainKey3,
            AppSettings.DefaultWikiHotkey, AppSettings.DefaultDevHotkey, AppSettings.DefaultSearchHotkey,
            AppSettings.DefaultMapStyleHotkey, AppSettings.DefaultAmmoChartHotkey,
            "PrtScn",
        };
        var bad = WalkthroughSteps.All.SelectMany(s => s.Hotkeys.Where(k => !defaults.Contains(k)).Select(k => $"{s.Title}: {k}")).ToList();
        Assert.True(bad.Count == 0, "Walkthrough steps mention hotkeys that are no longer defaults:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void EveryHotkeyWrittenInAStepBody_IsListedAndStillADefault()
    {
        var chord = new Regex(@"(?:(?:Ctrl|Alt|Shift)\+)+(?:F[0-9]{1,2}|[A-Z0-9]|`)|(?<![\w+])`(?= \(backtick\)| and|\.|,|\s|$)|Ctrl\+Shift\+F8");
        var problems = new List<string>();
        foreach (var step in WalkthroughSteps.All)
        {
            foreach (Match m in chord.Matches(step.Body))
            {
                var k = m.Value;
                if (!step.Hotkeys.Contains(k, StringComparer.OrdinalIgnoreCase))
                    problems.Add($"{step.Title}: body mentions {k}, which is not in the step's Hotkeys list");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void EveryLabelWrittenInQuotesOrAsAPath_IsListed()
    {
        // Labels a step names with the › path separator or as a button should be declared in UiLabels.
        var problems = new List<string>();
        foreach (var step in WalkthroughSteps.All)
        {
            foreach (var part in step.Body.Split('›').Skip(1))
            {
                var label = part.TrimStart().Split(new[] { '.', ',', '\n', '(' }, 2)[0].Trim();
                if (label.Length == 0) continue;
                if (!step.UiLabels.Any(l => label.StartsWith(l, StringComparison.Ordinal)))
                    problems.Add($"{step.Title}: path mentions \"{label}\", not in UiLabels");
            }
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
