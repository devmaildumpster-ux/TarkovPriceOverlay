using TarkovOverlay.Maps.Logs;
using TarkovOverlay.Maps.Quests;
using Xunit;

namespace TarkovOverlay.Maps.Tests;

public class QuestLogHistoryTests
{
    private const string Started = "5a68663e86f774501078f78a";
    private const string Finished = "5a68661a86f774500f48afb0";

    [Fact]
    public void ReadHistory_scans_every_log_folder_oldest_first()
    {
        var root = Directory.CreateTempSubdirectory("tpo-quest-logs");
        try
        {
            WriteSession(root.FullName, "log_2025.07.20_10-00-00_0.16",
                Application("2025-07-20 10:00:01.000 +00:00", "Pve"),
                Notification("2025-07-20 10:00:05.000 +00:00", 10, Started));
            WriteSession(root.FullName, "log_2025.07.29_11-00-00_0.16",
                Application("2025-07-29 11:00:01.000 +00:00", "regular"),
                Notification("2025-07-29 11:00:05.000 +00:00", 12, Finished));

            var ev = QuestLog.ReadHistory(root.FullName, "regular");
            Assert.Equal(2, ev.Count);
            Assert.Equal((Started, "started", "pve"), (ev[0].TaskId, ev[0].Status, ev[0].ModeId));
            Assert.Equal((Finished, "finished", "regular"), (ev[1].TaskId, ev[1].Status, ev[1].ModeId));
        }
        finally { try { root.Delete(true); } catch { /* temp */ } }
    }

    [Fact]
    public void ReadHistory_uses_the_folders_session_mode_for_earlier_quest_lines()
    {
        var root = Directory.CreateTempSubdirectory("tpo-quest-logs2");
        try
        {
            // Quest message is written first; Session mode comes later in application.log.
            WriteSession(root.FullName, "log_2025.08.01_09-00-00_0.16",
                Notification("2025-08-01 09:00:02.000 +00:00", 10, Started),
                Application("2025-08-01 09:00:10.000 +00:00", "Pve"));

            var ev = QuestLog.ReadHistory(root.FullName, "regular");
            var e = Assert.Single(ev);
            Assert.Equal("pve", e.ModeId);
            Assert.Equal("started", e.Status);
        }
        finally { try { root.Delete(true); } catch { /* temp */ } }
    }

    [Fact]
    public void Apply_started_then_finished_updates_progress_and_pins()
    {
        var p = new ModeProgress();
        Assert.True(QuestLog.Apply(new QuestLogEntry("pve", Started, "started", DateTimeOffset.UtcNow), p, null));
        Assert.Equal(QuestState.Active, p.Get(Started));
        Assert.Contains(Started, p.Pinned);
        Assert.True(QuestLog.Apply(new QuestLogEntry("pve", Started, "finished", DateTimeOffset.UtcNow), p, null));
        Assert.Equal(QuestState.Complete, p.Get(Started));
        Assert.DoesNotContain(Started, p.Pinned);
    }

    private static void WriteSession(string logs, string folder, params (string File, string Text)[] files)
    {
        var dir = Path.Combine(logs, folder);
        Directory.CreateDirectory(dir);
        foreach (var (file, text) in files)
            File.WriteAllText(Path.Combine(dir, file), text);
    }

    private static (string, string) Application(string ts, string mode) =>
        ("application.log", $"{ts}|0.16.8.1|Info|application|Session mode: {mode}\n");

    private static (string, string) Notification(string ts, int type, string id) =>
        ("notifications.log",
            $"{ts}|0.16.8.1|Info|notifications|Got notification | ChatMessageReceived\n" +
            "{ \"message\": { \"type\": " + type + ", \"templateId\": \"" + id + " description\" } }\n");
}
