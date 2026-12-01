using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using TarkovOverlay.App.Native;
using TarkovOverlay.App.Services;
using TarkovOverlay.Core.Detection;
using TarkovOverlay.Core.Recognition;
using TarkovOverlay.Maps.Extracts;

namespace TarkovOverlay.App.Map;

/// <summary>
/// Experimental (off by default): when O is double-tapped in raid with Tarkov in front, captures the top-right of the
/// game window (where the exit list appears) ~0.7 s and ~1.5 s later, OCRs it and matches lines against this map's exits.
/// Polls every 16 ms and also reads GetAsyncKeyState's latch bit so a quick double-tap is not missed. A single O (raid
/// timer only) does not start a read and does not block a double-tap that follows. Pixels stay in memory.
/// </summary>
internal sealed class ExitListReader : IDisposable
{
    private const int VK_O = 0x4F;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private readonly MapFeature _f;
    private readonly DispatcherTimer _timer;
    private readonly ExitListTrigger _trigger = new();
    private volatile bool _busy, _retrigger;
    private uint _gamePid;

    public ExitListReader(MapFeature f, Dispatcher ui)
    {
        _f = f;
        _timer = new DispatcherTimer(DispatcherPriority.Background, ui) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Poll();
    }

    public void Start() { _timer.Start(); Log.Write("map: exit-list reader on (double-tap O in raid)"); }
    public void Dispose() { _timer.Stop(); }

    private void Poll()
    {
        short state = GetAsyncKeyState(VK_O);
        bool down = (state & 0x8000) != 0;
        bool latched = (state & 0x0001) != 0;
        var action = _trigger.Observe(DateTimeOffset.Now, down, latched, _busy);
        if (GameWindow() is not { } rect) return;
        if (action == ExitListTrigger.Action.Retrigger) { _retrigger = true; return; }
        if (action != ExitListTrigger.Action.Started) return;
        _busy = true;
        _ = ReadAsync(rect);
    }

    private PixelRect? GameWindow()
    {
        var h = NativeMethods.GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        NativeMethods.GetWindowThreadProcessId(h, out var pid);
        if (pid != _gamePid)
        {
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (!p.ProcessName.StartsWith("EscapeFromTarkov", StringComparison.OrdinalIgnoreCase)) return null;
                _gamePid = pid;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        }
        if (!NativeMethods.GetWindowRect(h, out var r) || r.Right - r.Left < 200 || r.Bottom - r.Top < 200) return null;
        return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private async Task DelayCaptureAsync(int ms)
    {
        int remaining = ms;
        while (remaining > 0)
        {
            int slice = Math.Min(50, remaining);
            await Task.Delay(slice);
            if (!_retrigger) { remaining -= slice; continue; }
            _retrigger = false;
            remaining = ms; // list was opened again; wait out the fade-in from this press
        }
    }

    private async Task ReadAsync(PixelRect game)
    {
        try
        {
            var exits = _f.Panel.CurrentExtracts.Where(e => e.Kind != ExtractKind.Transit).Select(e => (e.Id, e.Name)).ToList();
            if (exits.Count == 0) return;
            var region = HudTextIsolator.ExitListRegion(game);
            bool winOk = _f.App.WindowsOcr.IsAvailable;
            IOcrEngine primary = winOk ? _f.App.WindowsOcr : _f.App.Tesseract;
            var found = new Dictionary<string, ExitListMatcher.Match>();
            var allLines = new List<string>();

            async Task RunPassAsync(IOcrEngine engine, RgbImage image, double scale, int delay, string tag)
            {
                var read = await engine.RecognizeAsync(image, scale, CancellationToken.None);
                allLines.AddRange(read.Lines);
                var ms = ExitListMatcher.MatchLines(read.Lines, exits);
                foreach (var m in ms) found.TryAdd(m.ExtractId, m);
                Log.Write($"map: exit list OCR ({read.Engine} {tag}, +{delay} ms): {string.Join(" | ", read.Lines)} → {ms.Count} matched");
            }

            async Task RunAllPassesAsync(RgbImage img, int delay)
            {
                var raw = HudTextIsolator.ScaleExitList(img);
                var isolated = HudTextIsolator.PrepareExitList(img);
                await RunPassAsync(primary, raw, 1.0, delay, "raw");
                await RunPassAsync(primary, isolated, 1.0, delay, "hud");
                if (winOk && _f.App.Tesseract.IsAvailable)
                {
                    await RunPassAsync(_f.App.Tesseract, raw, 1.0, delay, "raw");
                    await RunPassAsync(_f.App.Tesseract, isolated, 1.0, delay, "hud");
                }
            }

            // 1.2.7+: both reads always run and their matches add up (the list fades in, and one read can miss a row).
            // 1.4.1: crop to the lime header panel when it is visible, OCR the raw upscale AND a thresholded
            // copy (the old wide top-hat hollowed 1-pixel muted-grey glyphs so only a long name like
            // "Power Line Passage (Flare)" survived). Tesseract always sees the raw pass too, not just the isolate.
            await DelayCaptureAsync(700);
            var img1 = Desktop.Capture(region);
            await RunAllPassesAsync(img1, 700);

            await DelayCaptureAsync(800);
            var img2 = Desktop.Capture(region);
            await RunAllPassesAsync(img2, 800);

            Log.Write($"map: exit list read: {(found.Count == 0 ? "nothing matched" : string.Join(", ", found.Values.Select(m => $"{m.ExtractName} ({m.Score:0.00})")))}");
            var side = ExitListMatcher.InferPlayerSide(allLines);
            if (side != null) _f.ApplyListSide(side);
            if (found.Count > 0) _f.SetListedExtracts(found.Keys.ToHashSet());
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or ExternalException)
        {
            Log.Write("map: exit list read failed: " + ex.Message);
        }
        finally
        {
            if (_retrigger)
            {
                _retrigger = false;
                if (GameWindow() is { } again)
                    _ = ReadAsync(again); // stay busy until this follow-up read finishes
                else
                    _busy = false;
            }
            else
                _busy = false;
        }
    }
}
