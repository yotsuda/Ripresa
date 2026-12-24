using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Ripresa.Core;

// A time in which nothing but waiting happened: from and to, in Unix milliseconds.
public sealed record Cut(long From, long To);

// Films a scene as it happens.
public interface IClipCamera
{
    // Returns null when the camera runs, or why it does not.
    string? Start(string clipPath);
    // Keeps the given seconds from `from` on, without the times cut out; returns why there is no clip, or null.
    string? Stop(DateTimeOffset from, double seconds, IReadOnlyList<Cut> cuts);
    // Where something is written in the window, or why it is not found.
    (Place? Place, string? Problem) Find(Gesture sought) => (null, "this camera cannot find anything");
    // The line that is written in, up to the caret; null when there is none.
    Place? Caret() => null;
    // Clicks it or chooses from it; returns why not, or null.
    string? Use(Gesture gesture, Place place) => "this camera cannot use anything";
}

// A VS Code window of its own to film in (Windows): a fresh profile with only
// the extensions named, at a size whose text can still be read in the video.
// Only this window is filmed, whatever else is on the screen.
public sealed class EditorWindow : IScreenshotter, IClipCamera, IDisposable
{
    private readonly Process _editor;
    private readonly nint _handle;
    private Process? _camera;
    private string _clip = "", _raw = "";
    private long _zeroMs;                        // the wall clock at the raw clip's time 0

    private readonly WindowText _text;

    private EditorWindow(Process editor, nint handle, WindowText text) => (_editor, _handle, _text) = (editor, handle, text);

    public (Place? Place, string? Problem) Find(Gesture sought) => _text.Find(sought, TimeSpan.FromSeconds(1));
    public string? Use(Gesture gesture, Place place) => _text.Use(gesture, place);
    public Place? Caret() => _text.Caret();

    // The window is drawn finer than the screen is, and may be larger than it: the camera
    // goes close, and the letters stay sharp. It has room for as much as 1280x720 have.
    private const double Fineness = 2.25;

    public static EditorWindow Open(string codeCommand, string profileDir, string workspace,
        string planPath, IEnumerable<string> extensions)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("--launch films with Windows' own window capture; there is none here yet.");
        // VS Code lists the folder once: what is put there later it does not see.
        var extensionsDir = Path.Combine(profileDir, "extensions");
        if (Directory.Exists(extensionsDir)) Directory.Delete(extensionsDir, recursive: true);
        foreach (var source in extensions.Prepend("yotsuda.ripresa").Select(FindExtension).GroupBy(e => e.Id).Select(g => g.Last()))
            Install(source.Folder, Path.Combine(extensionsDir, source.Id));

        var port = WindowText.FreePort();
        var start = new ProcessStartInfo(CodeExecutable(codeCommand))
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "--user-data-dir", Path.Combine(profileDir, "user-data"), "--extensions-dir", extensionsDir,
            $"--remote-debugging-port={port}", $"--force-device-scale-factor={Fineness.ToString(CultureInfo.InvariantCulture)}",
            // A window behind another one is drawn all the same.
            "--disable-features=CalculateNativeWinOcclusion", "--disable-audio-output", "--disable-backgrounding-occluded-windows", "--disable-renderer-backgrounding",
            "--disable-workspace-trust", "--skip-welcome", "--skip-release-notes", "--new-window", workspace })
            start.ArgumentList.Add(argument);
        start.Environment["RIPRESA_PLAN"] = planPath;
        // For a program in a terminal that has to know the shooter (one that is signed in, say).
        start.Environment["RIPRESA_HOME"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        // Extensions keep things outside the profile too, in the home folder and AppData (Lily# puts its
        // MCP server there). The film has its own, so the shooter's are neither changed nor shown.
        foreach (var (name, folder) in new[] { ("USERPROFILE", "home"), ("HOME", "home"),
            ("APPDATA", @"home\AppData\Roaming"), ("LOCALAPPDATA", @"home\AppData\Local") })
            start.Environment[name] = Directory.CreateDirectory(Path.Combine(profileDir, folder)).FullName;
        // From a terminal inside VS Code, Code.exe would be told to run as Node.
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("VSCODE_") || k == "ELECTRON_RUN_AS_NODE").ToList())
            start.Environment.Remove(name);

        var editor = Process.Start(start) ?? throw new InvalidOperationException("VS Code did not start");
        editor.BeginOutputReadLine();            // its own log is not the recording's
        editor.BeginErrorReadLine();
        for (var i = 0; i < 120; i++)
        {
            Thread.Sleep(500);
            editor.Refresh();
            if (editor.HasExited) throw new InvalidOperationException($"VS Code ended at once ({editor.ExitCode})");
            if (editor.MainWindowHandle == 0) continue;
            ShowWindow(editor.MainWindowHandle, 1);
            // In real pixels, whatever the screen's own scale is.
            var scaled = SetThreadDpiAwarenessContext(-4);
            SetWindowPos(editor.MainWindowHandle, 0, 100, 80, (int)(1280 * Fineness), (int)(720 * Fineness), 0x14); // no other order, no activation
            SetThreadDpiAwarenessContext(scaled);
            return new EditorWindow(editor, editor.MainWindowHandle, new WindowText(port));
        }
        editor.Kill(entireProcessTree: true);
        throw new InvalidOperationException("VS Code opened no window");
    }

    // What is seen in the window besides the storyboard's files: the editor and the
    // extensions, by what is in them. Ripresa's own is not seen.
    public static string Fingerprint(string codeCommand, IEnumerable<string> extensions) =>
        string.Join("\n", extensions.Select(FindExtension).Where(e => e.Id != "yotsuda.ripresa").Select(e => e.Id + " " +
                (Directory.Exists(e.Folder) ? Takes.HashFolder(e.Folder) : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(e.Folder)))))
            .Prepend("editor " + FileVersionInfo.GetVersionInfo(CodeExecutable(codeCommand)).FileVersion));

    private static void Install(string source, string target)
    {
        if (Directory.Exists(source)) { Sandbox.CopyTree(source, target); return; }
        using var package = ZipFile.OpenRead(source);
        foreach (var entry in package.Entries.Where(e => e.FullName.StartsWith("extension/") && e.Name.Length > 0))
        {
            var file = Sandbox.Resolve(target, entry.FullName["extension/".Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            entry.ExtractToFile(file, overwrite: true);
        }
    }

    // A .vsix, an extension's folder, or the id of one installed here (the newest).
    private static (string Id, string Folder) FindExtension(string name)
    {
        if (name.EndsWith(".vsix", StringComparison.OrdinalIgnoreCase) && File.Exists(name))
        {
            using var package = ZipFile.OpenRead(name);
            using var manifest = JsonDocument.Parse(package.GetEntry("extension/package.json")!.Open());
            return (IdOf(manifest), Path.GetFullPath(name));
        }
        if (File.Exists(Path.Combine(name, "package.json")))
        {
            using var package = JsonDocument.Parse(File.ReadAllText(Path.Combine(name, "package.json")));
            return (IdOf(package), Path.GetFullPath(name));
        }
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vscode", "extensions");
        var newest = (Directory.Exists(installed) ? Directory.GetDirectories(installed, name + "-*") : [])
            .Select(folder => (Folder: folder, Version: Path.GetFileName(folder)[(name.Length + 1)..].Split('-')[0]))
            .Where(e => Version.TryParse(e.Version, out _))
            .OrderByDescending(e => Version.Parse(e.Version)).FirstOrDefault();
        return newest.Folder is { } found ? (name.ToLowerInvariant(), found)
            : throw new ArgumentException($"extension '{name}' is neither a .vsix, nor a folder, nor installed in VS Code");
    }

    private static string IdOf(JsonDocument package) =>
        $"{package.RootElement.GetProperty("publisher").GetString()}.{package.RootElement.GetProperty("name").GetString()}".ToLowerInvariant();

    // `code` is a script in bin\; the program is beside bin.
    private static string CodeExecutable(string command)
    {
        if (File.Exists(command) && command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return command;
        var folders = File.Exists(command) ? [Path.GetDirectoryName(Path.GetFullPath(command))!]
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Where(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, command + ".cmd")));
        return folders.Select(dir => Path.GetFullPath(Path.Combine(dir, "..", "Code.exe"))).FirstOrDefault(File.Exists)
            ?? throw new ArgumentException($"VS Code was not found from '{command}'; give its Code.exe with --code");
    }

    private string Source => $"gfxcapture=hwnd={_handle}:max_framerate=30:capture_cursor=0:width=-2:height=-2,hwdownload,format=bgra";

    public string? Capture(string pngPath) =>
        Ffmpeg(["-filter_complex", Source, "-frames:v", "1", pngPath]) ?? (File.Exists(pngPath) ? null : "ffmpeg took no picture");

    public string? Start(string clipPath)
    {
        (_clip, _raw) = (clipPath, clipPath + ".raw.nut");
        // A frame comes only when the window changes. Each one carries the time it
        // came at and is written at once, so the last change is not lost.
        _zeroMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var filter = $"{Source},{SceneEncoder.Bt709},setpts=(RTCTIME-{_zeroMs}000)/(TB*1000000)";
        var (errors, filmed) = ("", 0);
        try { _camera = Camera(filter, _raw, frames => filmed = frames, error => errors += error); }
        catch (Win32Exception) { return "ffmpeg was not found; it films the scenes"; }
        // The scene begins when the window has stood still: what was opened is
        // drawn by then, and what started with the editor is done.
        var (seen, since, began) = (0, DateTime.UtcNow, DateTime.UtcNow);
        while (DateTime.UtcNow - began < TimeSpan.FromSeconds(40) && !_camera.HasExited)
        {
            Thread.Sleep(100);
            if (filmed != seen) (seen, since) = (filmed, DateTime.UtcNow);
            else if (seen > 0 && DateTime.UtcNow - since > TimeSpan.FromSeconds(3)) return null;
        }
        var never = seen > 0 && !_camera.HasExited ? "the window never stands still: something in it moves all the time"
            : "no picture came from the window";
        StopCamera();
        return $"the camera did not start: {(errors.Length > 0 ? errors : never)}";
    }
    public string? Stop(DateTimeOffset from, double seconds, IReadOnlyList<Cut> cuts)
    {
        if (_camera is null) return "the camera is not running";
        StopCamera();
        var length = Math.Max(0, (from.ToUnixTimeMilliseconds() - _zeroMs) / 1000.0) + seconds + cuts.Sum(c => c.To - c.From) / 1000.0;
        // Between two changes the picture stands still, and so it does after the last one.
        // -copyts: the frames keep their times; ffmpeg would move the first one to 0.
        var problem = Ffmpeg(["-copyts", "-i", _raw, "-vf", $"fps=30:start_time=0,tpad=stop_mode=clone:stop_duration={N(length)},{Kept(from, _zeroMs, seconds, cuts)}",
            "-c:v", "libx264", "-preset", "medium", "-crf", "16", "-pix_fmt", "yuv420p", _clip]);
        if (problem is null) File.Delete(_raw);
        return problem;
    }

    // What the film keeps of a raw clip that began at zeroMs: from `from` on, without what is cut out.
    internal static string Kept(DateTimeOffset from, long zeroMs, double seconds, IReadOnlyList<Cut> cuts)
    {
        string At(long ms) => N((ms - from.ToUnixTimeMilliseconds()) / 1000.0);
        return $"trim=start={N(Math.Max(0, (from.ToUnixTimeMilliseconds() - zeroMs) / 1000.0))},setpts=PTS-STARTPTS" +
            (cuts.Count == 0 ? "" : $",select='not({string.Join("+", cuts.Select(c => $"gte(t,{At(c.From)})*lt(t,{At(c.To)})"))})',setpts=N/30/TB") +
            $",trim=duration={N(seconds)}";
    }

    internal static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    // Films what the filter captures into a file whose frames keep the times they came at; says how many there are by now.
    internal static Process Camera(string filter, string raw, Action<int> filmed, Action<string?> error)
    {
        var start = new ProcessStartInfo("ffmpeg")
            { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y", "-progress", "pipe:1", "-stats_period", "0.1",
            "-filter_complex", filter, "-fps_mode", "passthrough", "-c:v", "libx264", "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "8", "-flush_packets", "1", raw })
            start.ArgumentList.Add(argument);
        var camera = Process.Start(start) ?? throw new Win32Exception("ffmpeg did not start");
        camera.ErrorDataReceived += (_, e) => error(e.Data);
        camera.OutputDataReceived += (_, e) =>
        {
            if (e.Data?.StartsWith("frame=") == true && int.TryParse(e.Data[6..], out var frames)) filmed(frames);
        };
        camera.BeginErrorReadLine();
        camera.BeginOutputReadLine();
        return camera;
    }

    private void StopCamera()
    {
        End(_camera);
        _camera = null;
    }

    internal static void End(Process? camera)
    {
        if (camera is null) return;
        try
        {
            camera.StandardInput.Write("q"); // ffmpeg's own way to end
            camera.StandardInput.Flush();
        }
        catch (IOException) { } // it has ended already
        // While the window stands still ffmpeg waits for a frame and does not hear it.
        // Every frame is in the file already, so it can as well be ended.
        if (!camera.WaitForExit(1500)) { camera.Kill(); camera.WaitForExit(); }
        camera.Dispose();
    }

    internal static string? Ffmpeg(string[] arguments)
    {
        try
        {
            var run = Processes.Run("ffmpeg", ["-hide_banner", "-nostdin", "-loglevel", "error", "-y", .. arguments], TimeSpan.FromMinutes(3));
            return run.TimedOut ? "ffmpeg timed out" : run.ExitCode != 0 ? "ffmpeg: " + run.Error.Trim() : null;
        }
        catch (Win32Exception) { return "ffmpeg was not found; it films the scenes"; }
    }

    public void Dispose()
    {
        StopCamera();
        if (!_editor.HasExited)
        {
            _editor.CloseMainWindow();
            if (!_editor.WaitForExit(5000)) _editor.Kill(entireProcessTree: true);
        }
        _editor.Dispose();
    }

    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
