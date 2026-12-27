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

// What the viewer is shown: a place in the window, from one second of the scene to another.
public sealed record Mark(double From, double To, Place Place)
{
    public static string FileOf(string frames, string scene) => Path.Combine(frames, scene + ".marks.json");
}

// Where the mouse was pressed in the window, and when.
public sealed record Click(double At, double X, double Y)
{
    public static string FileOf(string frames, string scene) => Path.Combine(frames, scene + ".clicks.json");
}

// Where the hand writes: the line it is in, up to the caret, and from when to when.
public sealed record Hand(double From, double To, Place Place)
{
    public static string FileOf(string frames, string scene) => Path.Combine(frames, scene + ".hands.json");
}

public static class Recorder
{
    // Marker protocol directory layout:
    //   plan.json            written here, read by the extension
    //   sandbox/                the workspace the editor opens
    //   markers/step-<n>.request  extension: do or observe step n
    //   markers/step-<n>.result   recorder: { ok, message } from the adapter
    //   markers/step-<n>.hand   extension: the hand has chosen a place or typed, from when to when
    //   markers/<scene>.roll    extension: film from here (a scene with gestures)
    //   markers/<scene>.rolling recorder: the camera runs
    //   markers/<scene>.ready   extension: scene is on screen; for one filmed, the
    //                           time it began (Unix milliseconds)
    //   markers/<scene>.cuts    extension, before it: the waiting to cut out, from and to
    //   markers/<scene>.ack     recorder: screenshot taken, continue
    //   markers/done            extension: replay finished
    //   markers/failed          extension: replay stopped, message inside
    //   frames/<scene>.png|.mp4  the screenshots and clips
    //   frames/<scene>.times.json  extension: when each gesture really happened
    //   frames/<scene>.marks.json  where what is pointed at was, and when
    //   frames/<scene>.hands.json  where was written, and when
    //   frames/<scene>.clicks.json where the mouse was pressed, and when
    //   frames/<scene>.take.json   what they were made from (Takes.cs)
    //   events.jsonl            written by the extension; here again when only some
    //                           scenes were filmed
    //   environment.json        written here
    public static (bool Ok, string Message) Run(
        Storyboard board, string storyboardDir, string outDir,
        IScreenshotter screenshotter, RecordEnvironment environment,
        TimeSpan? timeout = null, ICaptureAdapter? adapter = null, string? workspace = null,
        IClipCamera? camera = null, Action? planWritten = null,
        string? setting = null, bool all = false, Action<string>? say = null)
    {
        var plan = CapturePlanner.Compile(board);
        var markers = Path.Combine(outDir, "markers");
        var frames = Path.Combine(outDir, "frames");
        var sceneNames = board.Scenes.Select(s => s.Name).ToList();
        // Without a setting nobody can tell whether an earlier take still holds.
        var takes = setting is null ? null : new Takes(frames, plan, setting);
        var toFilm = sceneNames.Where(s => all || takes?.Holds(s) != true).ToList();
        var log = Path.Combine(outDir, "events.jsonl");
        // Markers of an earlier recording would end this one at once. They go before
        // anything of this one is there, so none of the editor's new marks goes with them.
        if (Directory.Exists(markers))
            foreach (var old in Directory.GetFiles(markers)) File.Delete(old);
        Directory.CreateDirectory(markers);
        Directory.CreateDirectory(frames);
        File.WriteAllText(Path.Combine(outDir, "plan.json"), plan.ToJson(workspace, toFilm.Count == sceneNames.Count ? null : toFilm));
        if (toFilm.Count == 0)
        {
            File.WriteAllText(log, takes!.Log());
            return (true, "Every scene is filmed as the storyboard has it; nothing to film.");
        }
        if (toFilm.Count < sceneNames.Count) say?.Invoke("filming again: " + string.Join(", ", toFilm));
        void WriteEnvironment() => File.WriteAllText(Path.Combine(outDir, "environment.json"),
            JsonSerializer.Serialize(environment,
                new JsonSerializerOptions { WriteIndented = true }));
        WriteEnvironment();
        planWritten?.Invoke();

        string? filming = null;
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(5));
        var photographed = new HashSet<string>();
        var answered = new HashSet<int>();
        var marks = new List<Mark>();                // of the scene being filmed
        var pointedLast = -2;                        // the step that pointed last
        var clicks = new List<Click>();
        var hands = new List<Hand>();
        var handsSeen = new HashSet<int>();
        void Forget(string scene)
        {
            foreach (var file in new[] { Mark.FileOf(frames, scene), Click.FileOf(frames, scene), Hand.FileOf(frames, scene), Path.Combine(frames, scene + ".times.json") })
                File.Delete(file);
        }
        // The editor may still be writing what is already there to see.
        static string Written(string file)
        {
            for (var i = 0; ; i++)
                try { return File.ReadAllText(file); }
                catch (IOException) when (i < 50) { Thread.Sleep(20); }
        }
        StepResult InWindow(CaptureStep step)
        {
            if (camera is null) return new(false, "only ripresa record --launch can use the window");
            var looking = System.Diagnostics.Stopwatch.StartNew();
            if (step.Action == "wait")
            {
                if (Awaited.Of(step.Text) is not { } awaited) return new(false, "not written in a form that can be done");
                var rolling = Written(Path.Combine(markers, $"step-{step.Index}.request")) == "rolling"; // the camera runs
                while (true)
                {
                    Place? there; string? missing;
                    // A window at hard work may not answer at once.
                    try { (there, missing) = camera.Find(awaited); }
                    catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or System.Net.WebSockets.WebSocketException) { (there, missing) = (null, "the window did not answer: " + ex.Message); }
                    if (there is not null) return new(true, FormattableString.Invariant($"{(awaited.Target == "console" ? "console " : "")}\"{awaited.Text}\" was there after {looking.Elapsed.TotalSeconds:0} s"));
                    if (looking.Elapsed > (rolling ? Awaited.LongestFilmed : Awaited.Longest)) return new(false, missing!);
                    Thread.Sleep(500);
                }
            }
            var filmed = toFilm.Contains(step.Scene);
            var (place, problem) = camera.Find(step.Gesture!);
            // Without the camera nothing waits for what the product still has to draw. With it, a dialog of the
            // system may open a little late: the film shows the pointer waiting, which is what happened.
            while (place is null && looking.Elapsed < TimeSpan.FromSeconds(filmed ? 4 : 15)) (place, problem) = camera.Find(step.Gesture!);
            if (place is null) return new(false, problem!);
            // What is pointed at is lit up where it was found: a message that another one still pushes
            // aside is waited for until it lies still.
            for (var i = 0; filmed && step.Gesture!.Action == "point" && i < 6; i++)
            {
                Thread.Sleep(400);
                if (camera.Find(step.Gesture).Place is not { } later || later == place) break;
                place = later;
            }
            // The request says when: a little later than planned if the editor was busy.
            var from = double.TryParse(Written(Path.Combine(markers, $"step-{step.Index}.request")),
                System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : step.Beats![0];
            from += looking.Elapsed.TotalSeconds; // lit up once it is there, not while it is looked for
            if (step.Gesture!.Action != "point")
            {
                if (camera.Use(step.Gesture, place) is { } refused) return new(false, refused);
                if (filmed)
                {
                    // The arrow of a list is at its right end.
                    clicks.Add(new(from, place.X + place.W * (step.Gesture.Action == "choose" ? 0.85 : 0.5), place.Y + place.H / 2));
                    File.WriteAllText(Click.FileOf(frames, step.Scene), JsonSerializer.Serialize(clicks));
                }
                return new(true, step.Gesture.Action == "choose" ? $"chose \"{step.Gesture.Text}\"" : $"clicked \"{step.Gesture.Text}\"");
            }
            // Two things pointed at one after the other belong together: the first stays lit until the second goes out.
            if (marks.Count > 0 && pointedLast == step.Index - 1) marks[^1] = marks[^1] with { To = from + step.Beats![1] - step.Beats[0] };
            pointedLast = step.Index;
            marks.Add(new(from, from + step.Beats![1] - step.Beats[0], place));
            File.WriteAllText(Mark.FileOf(frames, step.Scene), JsonSerializer.Serialize(marks));
            return new(true, $"pointed at \"{step.Gesture.Text}\"");
        }
        // What was filmed well stays, also when a later scene went wrong.
        void KeepTakes()
        {
            if (takes is null || !File.Exists(log)) return;
            var events = Freshness.ReadEvents(File.ReadAllText(log));
            foreach (var scene in photographed) takes.Keep(scene, events);
        }
        while (DateTime.UtcNow < deadline)
        {
            var failed = Path.Combine(markers, "failed");
            if (File.Exists(failed))
            {
                KeepTakes();
                return (false, "Replay stopped in the editor: " + Written(failed).Trim());
            }
            // The editor cannot observe the product; the adapter can. It works on
            // the sandbox the editor has open, so both see the same files.
            foreach (var step in plan.Steps.Where(s => s.Scene == filming && s.Gesture is { InWindow: false } && !handsSeen.Contains(s.Index)))
            {
                var hand = Path.Combine(markers, $"step-{step.Index}.hand");
                if (!File.Exists(hand)) continue;
                double[]? wrote;
                try { wrote = JsonSerializer.Deserialize<double[]>(File.ReadAllText(hand)); }
                catch (Exception ex) when (ex is IOException or JsonException) { continue; } // it is still being written
                handsSeen.Add(step.Index);
                // Only the camera goes by it: a take without it is as good.
                if (wrote is not [var from, var to] || camera?.Caret() is not { } line) continue;
                hands.Add(new(from, to, line));
                File.WriteAllText(Hand.FileOf(frames, step.Scene), JsonSerializer.Serialize(hands));
            }
            foreach (var step in plan.Steps)
            {
                if (answered.Contains(step.Index)) continue;
                if (!File.Exists(Path.Combine(markers, $"step-{step.Index}.request"))) continue;
                StepResult result;
                if (step.Kind == StepKind.Expect) adapter?.Changed();
                try { result = step.Gesture?.InWindow == true || step is { Kind: StepKind.Do, Action: "wait" } ? InWindow(step) : adapter?.Execute(step) ?? new(false, "the recorder has no adapter"); }
                catch (Exception ex) { result = new(false, ex.Message); }
                answered.Add(step.Index);
                // Written aside and renamed: the editor never reads half of it.
                var answer = Path.Combine(markers, $"step-{step.Index}.result");
                File.WriteAllText(answer + ".tmp", JsonSerializer.Serialize(
                    new { ok = result.Ok, message = result.Message }));
                File.Move(answer + ".tmp", answer, overwrite: true);
            }
            foreach (var scene in toFilm)
            {
                if (photographed.Contains(scene)) continue;
                var clip = Path.Combine(frames, scene + ".mp4");
                if (filming != scene && File.Exists(Path.Combine(markers, scene + ".roll")))
                {
                    if (camera is null)
                        return (false, $"Scene '{scene}' has gestures to film; only ripresa record --launch can.");
                    takes?.Forget(scene);
                    if (camera.Start(clip) is { } dark) return (false, dark);
                    filming = scene;
                    marks.Clear();
                    clicks.Clear();
                    hands.Clear();
                    Forget(scene);
                    File.WriteAllText(Path.Combine(markers, scene + ".rolling"), "ok");
                }
                if (!File.Exists(Path.Combine(markers, scene + ".ready"))) continue;
                var png = Path.Combine(frames, scene + ".png");
                takes?.Forget(scene);
                var error = screenshotter.Capture(png);
                if (error is not null) return (false, error);
                if (filming == scene)
                {
                    if (!long.TryParse(Written(Path.Combine(markers, scene + ".ready")), out var began)) continue;
                    var seconds = board.Scenes.First(s => s.Name == scene).DurationSeconds ?? 0;
                    var cutFile = Path.Combine(markers, scene + ".cuts");
                    var cuts = File.Exists(cutFile) ? JsonSerializer.Deserialize<long[][]>(Written(cutFile))!.Select(c => new Cut(c[0], c[1])).ToList() : [];
                    if (camera!.Stop(DateTimeOffset.FromUnixTimeMilliseconds(began), seconds, cuts) is { } lost) return (false, lost);
                }
                else
                {
                    File.Delete(clip); // of an earlier take: a clip wins over a picture
                    Forget(scene);
                }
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
                var missing = toFilm.Where(s => !photographed.Contains(s)).ToList();
                KeepTakes();
                if (missing.Count == 0 && toFilm.Count < sceneNames.Count) File.WriteAllText(log, takes!.Log());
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
