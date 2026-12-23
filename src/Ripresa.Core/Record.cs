using System.Diagnostics;
using System.Text.Json;

namespace Ripresa.Core;

// The external recorder: replay the capture plan in a real editor window
// and photograph each scene. The VS Code API cannot screenshot its own
// window, so the work splits in two:
//   - inside the editor, the Ripresa extension replays plan.json and, at
//     each scene boundary, writes a marker file and waits for an ack;
//   - outside, this recorder watches for markers, takes the screenshot
//     with an OS tool, and writes the ack.
// The protocol is files in one directory, so either side can be replaced.

public sealed record RecordEnvironment(
    string Os, string Theme, int? Width, int? Height, string? CodeVersion);

public interface IScreenshotter
{
    // Returns null on success, or why no screenshot could be taken.
    string? Capture(string pngPath);
}

// OS screenshot tools, tried in order. A missing tool is reported, never
// papered over with a placeholder image.
public sealed class OsScreenshotter : IScreenshotter
{
    // Without DPI awareness Windows reports a scaled display as smaller than it
    // is (1920x1200 at 150% as 1280x800), and the picture is not the screen's.
    private static string WindowsScript(string pngPath) => $$"""
        $ErrorActionPreference = 'Stop'
        Add-Type -Namespace Ripresa -Name Dpi -MemberDefinition '[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();'
        [void][Ripresa.Dpi]::SetProcessDPIAware()
        Add-Type -AssemblyName System.Windows.Forms,System.Drawing
        $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        $i = New-Object System.Drawing.Bitmap $b.Width,$b.Height
        [System.Drawing.Graphics]::FromImage($i).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
        $i.Save('{{pngPath.Replace("'", "''")}}')
        """;

    public string? Capture(string pngPath)
    {
        var attempts = new List<(string File, string Args)>();
        if (OperatingSystem.IsMacOS())
            attempts.Add(("screencapture", $"-x \"{pngPath}\""));
        else if (OperatingSystem.IsWindows())
            attempts.Add(("powershell", "-NoProfile -EncodedCommand " + Convert.ToBase64String(
                System.Text.Encoding.Unicode.GetBytes(WindowsScript(pngPath)))));
        else
        {
            attempts.Add(("scrot", $"\"{pngPath}\""));
            attempts.Add(("import", $"-window root \"{pngPath}\""));
            attempts.Add(("gnome-screenshot", $"-f \"{pngPath}\""));
        }
        foreach (var (file, args) in attempts)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(file, args)
                    { UseShellExecute = false, RedirectStandardError = true });
                if (p is null) continue;
                p.WaitForExit(15000);
                if (p.ExitCode == 0 && File.Exists(pngPath)) return null;
            }
            catch { /* tool absent: try the next */ }
        }
        return "No screenshot tool worked (tried: " +
               string.Join(", ", attempts.Select(a => a.File)) + ").";
    }
}

public static class Recorder
{
    // Marker protocol directory layout:
    //   plan.json            written here, read by the extension
    //   sandbox/                the workspace the editor opens
    //   markers/step-<n>.request  extension: do or observe step n
    //   markers/step-<n>.result   recorder: { ok, message } from the adapter
    //   markers/<scene>.ready   extension: scene is on screen
    //   markers/<scene>.ack     recorder: screenshot taken, continue
    //   markers/done            extension: replay finished
    //   markers/failed          extension: replay stopped, message inside
    //   frames/<scene>.png      the screenshots
    //   events.jsonl            written by the extension
    //   environment.json        written here
    public static (bool Ok, string Message) Run(
        Storyboard board, string storyboardDir, string outDir,
        IScreenshotter screenshotter, RecordEnvironment environment,
        TimeSpan? timeout = null, ICaptureAdapter? adapter = null, string? workspace = null)
    {
        var plan = CapturePlanner.Compile(board);
        var markers = Path.Combine(outDir, "markers");
        var frames = Path.Combine(outDir, "frames");
        // Markers of an earlier recording would end this one at once. They go before
        // anything of this one is there, so none of the editor's new marks goes with them.
        if (Directory.Exists(markers))
            foreach (var old in Directory.GetFiles(markers)) File.Delete(old);
        Directory.CreateDirectory(markers);
        Directory.CreateDirectory(frames);
        File.WriteAllText(Path.Combine(outDir, "plan.json"), plan.ToJson(workspace));
        void WriteEnvironment() => File.WriteAllText(Path.Combine(outDir, "environment.json"),
            JsonSerializer.Serialize(environment,
                new JsonSerializerOptions { WriteIndented = true }));
        WriteEnvironment();

        var sceneNames = board.Scenes.Select(s => s.Name).ToList();
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(5));
        var photographed = new HashSet<string>();
        var answered = new HashSet<int>();
        while (DateTime.UtcNow < deadline)
        {
            var failed = Path.Combine(markers, "failed");
            if (File.Exists(failed))
                return (false, "Replay stopped in the editor: " + File.ReadAllText(failed).Trim());
            // The editor cannot observe the product; the adapter can. It works on
            // the sandbox the editor has open, so both see the same files.
            foreach (var step in plan.Steps)
            {
                if (answered.Contains(step.Index)) continue;
                if (!File.Exists(Path.Combine(markers, $"step-{step.Index}.request"))) continue;
                StepResult result;
                try { result = adapter?.Execute(step) ?? new(false, "the recorder has no adapter"); }
                catch (Exception ex) { result = new(false, ex.Message); }
                answered.Add(step.Index);
                // Written aside and renamed: the editor never reads half of it.
                var answer = Path.Combine(markers, $"step-{step.Index}.result");
                File.WriteAllText(answer + ".tmp", JsonSerializer.Serialize(
                    new { ok = result.Ok, message = result.Message }));
                File.Move(answer + ".tmp", answer, overwrite: true);
            }
            foreach (var scene in sceneNames)
            {
                if (photographed.Contains(scene)) continue;
                if (!File.Exists(Path.Combine(markers, scene + ".ready"))) continue;
                var png = Path.Combine(frames, scene + ".png");
                var error = screenshotter.Capture(png);
                if (error is not null) return (false, error);
                photographed.Add(scene);
                // The size the pictures have, not one that was meant.
                if (photographed.Count == 1 && PngSize(png) is { } size)
                {
                    environment = environment with { Width = size.Width, Height = size.Height };
                    WriteEnvironment();
                }
                File.WriteAllText(Path.Combine(markers, scene + ".ack"), "ok");
            }
            if (File.Exists(Path.Combine(markers, "done")))
            {
                var missing = sceneNames.Where(s => !photographed.Contains(s)).ToList();
                return missing.Count == 0
                    ? (true, $"Recorded {photographed.Count} scene(s) -> {frames}")
                    : (false, "Replay finished but no screenshot for: " + string.Join(", ", missing));
            }
            Thread.Sleep(100);
        }
        return (false, "Timed out waiting for the editor replay. " +
            "Is VS Code running with the Ripresa extension and the record command started?");
    }

    // From the PNG's header; null when the file is not a PNG.
    public static (int Width, int Height)? PngSize(string path)
    {
        var header = new byte[24];
        using var file = File.OpenRead(path);
        if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length
            || !header.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16)),
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20)));
    }

    // The exact command that launches an isolated editor for recording:
    // fresh user-data and extensions dirs, so the shooter's own settings,
    // recent files and notifications never appear on film.
    public static string LaunchCommand(string codePath, string profileDir, string workspaceDir) =>
        $"\"{codePath}\" --user-data-dir \"{Path.Combine(profileDir, "user-data")}\" " +
        $"--extensions-dir \"{Path.Combine(profileDir, "extensions")}\" " +
        $"--disable-workspace-trust --new-window \"{workspaceDir}\"";
}
