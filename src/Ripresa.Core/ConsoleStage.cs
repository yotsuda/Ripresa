using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Ripresa.Core;

// Real console windows to film in (Windows): the ones a storyboard opens, and the ones
// the programs in them open. Each window is filmed by itself, whatever else is on the
// screen, and the film puts them side by side, in the order they came.
public sealed class ConsoleStage : IScreenshotter, IClipCamera, IDisposable
{
    private const int Rows = 36, FontPixels = 45, Gap = 44;
    private const string Desk = "0x1c2350";      // what the windows stand on

    // Whether a storyboard is filmed in console windows, not in an editor.
    public static bool Films(Storyboard board) => Names(board).Count > 0;

    // The windows a storyboard has, by name, in the order they come.
    public static IReadOnlyList<string> Names(Storyboard board)
    {
        var names = new List<string>();
        foreach (var clause in board.Scenes.SelectMany(s => s.FindAll("do")))
        {
            var name = clause.RestText.TrimStart().StartsWith("console.open ", StringComparison.Ordinal) ? clause.FirstString
                : Awaited.Of(clause.RestText) is { Target: "console" } own ? own.Text : null;
            if (name is not null && !names.Contains(name)) names.Add(name);
        }
        return names;
    }

    // What is seen besides the storyboard's files.
    public static string Fingerprint => $"consoles 1 {Rows} {FontPixels} {Gap} {Desk} {Environment.OSVersion.Version}";

    private sealed class Window(string name, nint handle, uint pid, Process hand)
    {
        public string Name => name;
        public nint Handle => handle;
        public uint Pid => pid;
        public Process Hand => hand;
        public Process? Camera;
        public string Raw = "", Errors = "";
        public volatile int Filmed;
        public long FirstMs;                     // when its first picture came
    }

    private readonly object _gate = new();
    private readonly string _workspace, _home;
    private readonly int _planned, _columns;
    private readonly List<Process> _started = [];
    private readonly List<Window> _windows = [];
    private readonly HashSet<nint> _others = ConsoleWindows().Select(w => w.Handle).ToHashSet();
    private Window? _chosen;
    private bool _rolling;
    private string _clip = "";
    private long _zeroMs;                        // the wall clock at the raw clips' time 0

    public ConsoleStage(string workspace, string profileDir, int windows)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("console windows are filmed with Windows' own window capture; there is none here yet.");
        if (windows > 2) throw new ArgumentException($"the storyboard has {windows} consoles; more than two side by side cannot be read");
        (_workspace, _home, _planned) = (workspace, Path.Combine(profileDir, "home"), windows);
        _columns = windows == 1 ? 120 : 74;
    }

    public string Open(string name, string program, IEnumerable<string> arguments)
    {
        if (_windows.Any(w => w.Name == name)) throw new InvalidOperationException($"there is a console \"{name}\" already");
        // conhost itself: else the window would be the one of the shooter's own terminal, with their settings.
        // By the shell: else it would have the recorder's own output for its own.
        var start = new ProcessStartInfo("conhost.exe") { UseShellExecute = true, WorkingDirectory = _workspace, WindowStyle = ProcessWindowStyle.Minimized };
        foreach (var argument in arguments.Prepend(program)) start.ArgumentList.Add(argument);
        // As for an editor being filmed: a home of its own, and the way to the real one.
        var changed = new Dictionary<string, string?> { ["RIPRESA_HOME"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (var (variable, folder) in new[] { ("USERPROFILE", ""), ("HOME", ""), ("APPDATA", @"AppData\Roaming"), ("LOCALAPPDATA", @"AppData\Local") })
            changed[variable] = Directory.CreateDirectory(Path.Combine(_home, folder)).FullName;
        // The shell passes on the environment of this process, so it is changed for that long.
        var own = changed.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (variable, value) in changed) Environment.SetEnvironmentVariable(variable, value);
            _started.Add(Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start"));
        }
        finally { foreach (var (variable, value) in own) Environment.SetEnvironmentVariable(variable, value); }
        for (var i = 0; i < 100; i++)
        {
            if (Adopt(name)) return $"opened console \"{name}\"";
            Thread.Sleep(100);
        }
        throw new InvalidOperationException($"{program} opened no console window");
    }

    // Gives the name to a window that a program of the film has opened.
    private bool Adopt(string name)
    {
        var fresh = ConsoleWindows().FirstOrDefault(w => !_others.Contains(w.Handle) && _started.Any(p => IsBelow(w.Pid, (uint)p.Id)));
        if (fresh.Handle == 0) return false;
        _others.Add(fresh.Handle);
        var hand = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["console-hand", fresh.Pid.ToString(CultureInfo.InvariantCulture)])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
              StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false) })!;
        var window = new Window(name, fresh.Handle, fresh.Pid, hand);
        InPixels(() =>
        {
            ShowWindow(fresh.Handle, 4);         // as it is, without taking the focus
            Ask(window, new("size", Columns: _columns, Rows: Rows, FontHeight: (int)Math.Round(FontPixels * 96.0 / GetDpiForWindow(fresh.Handle))));
            SetWindowPos(fresh.Handle, 0, 40 + _windows.Count * 80, 20, 0, 0, 0x15); // no size, no other order, no activation
            return true;
        });
        lock (_gate)
        {
            _windows.Add(window);
            if (_rolling) Roll(window);
        }
        return true;
    }

    public void Choose(string name) => _chosen = Named(name);
    public void Type(string text) => Ask(Chosen, new("type", text));
    public void Press(string key) => Ask(Chosen, new("press", key));

    private Window Chosen => _chosen ?? throw new InvalidOperationException("no console is chosen: do go to console \"name\" first");
    private Window Named(string name) => _windows.FirstOrDefault(w => w.Name == name)
        ?? throw new InvalidOperationException($"no console \"{name}\" is there: write do console.open \"{name}\" \"program\", or do wait for console \"{name}\"");

    private static ConsoleHand.Answer Ask(Window window, ConsoleHand.Request request)
    {
        lock (window)
        {
            window.Hand.StandardInput.WriteLine(JsonSerializer.Serialize(request));
            window.Hand.StandardInput.Flush();
            var answer = window.Hand.StandardOutput.ReadLine() is { } line ? JsonSerializer.Deserialize<ConsoleHand.Answer>(line)! : new("the console is gone");
            return answer.Problem is { } problem ? throw new InvalidOperationException($"console \"{window.Name}\": {problem}") : answer;
        }
    }

    public (Place? Place, string? Problem) Find(Gesture sought)
    {
        if (sought.Target == "console")
        {
            if (_windows.All(w => w.Name != sought.Text) && !Adopt(sought.Text)) return (null, $"no program of the film has opened a console \"{sought.Text}\"");
            var own = Named(sought.Text);
            return _rolling && own.Filmed == 0 ? (null, $"no picture came from console \"{sought.Text}\"") : (On(own, 0, 0, _columns, Rows), null);
        }
        if (sought.Target is "preview" or "editor") return (null, $"there is no {sought.Target} here; say in console \"name\"");
        var places = new List<Place>();
        foreach (var window in sought.Console is { } name ? [Named(name)] : _windows.ToList())
        {
            var lines = Ask(window, new("read")).Lines!;
            for (var row = 0; row < lines.Count; row++)
                for (var at = lines[row].IndexOf(sought.Text, StringComparison.Ordinal); at >= 0; at = lines[row].IndexOf(sought.Text, at + 1, StringComparison.Ordinal))
                    places.Add(On(window, at, row, sought.Text.Length, 1));
        }
        var where = sought.Console is { } its ? $"console \"{its}\"" : "the consoles";
        return places.Count == 1 || places.Count > 0 && sought.Action == "wait" ? (places[0], null)
            : (null, places.Count == 0 ? $"\"{sought.Text}\" is not to be seen in {where}" : $"\"{sought.Text}\" is to be seen {places.Count} times in {where}; point at a longer text");
    }

    // Characters of a window, as a part of the picture.
    private Place On(Window window, int column, int row, int columns, int rows) => InPixels(() =>
    {
        var (width, height, slots) = Layout();
        var frame = Frame(window);
        var corner = new POINT();
        ClientToScreen(window.Handle, ref corner);
        GetClientRect(window.Handle, out var inside);
        double w = (double)inside.Right / _columns, h = (double)inside.Bottom / Rows;
        var (x, y) = slots[_windows.IndexOf(window)];
        return new Place((x + corner.X - frame.Left + column * w) / width, (y + corner.Y - frame.Top + row * h) / height, columns * w / width, rows * h / height);
    });

    private static RECT Frame(Window window)
    {
        DwmGetWindowAttribute(window.Handle, 9, out var frame, Marshal.SizeOf<RECT>());
        return frame;
    }

    // The picture's size, 16:9, and where each window stands in it. There is a place for those still to come.
    private (int Width, int Height, IReadOnlyList<(int X, int Y)> Slots) Layout() => InPixels(() =>
    {
        var frame = Frame(_windows[0]);
        var (w, h) = (frame.Right - frame.Left, frame.Bottom - frame.Top);
        return Layout(w, h, _planned);
    });

    public static (int Width, int Height, IReadOnlyList<(int X, int Y)> Slots) Layout(int w, int h, int windows)
    {
        var (width, height) = (windows * w + (windows + 1) * Gap, h + 2 * Gap);
        if (width * 9 < height * 16) width = height * 16 / 9; else height = width * 9 / 16;
        (width, height) = ((width + 1) / 2 * 2, (height + 1) / 2 * 2);
        var between = (width - windows * w) / (windows + 1);
        return (width, height, Enumerable.Range(0, windows).Select(i => (between + i * (w + between), (height - h) / 2)).ToList());
    }

    private string Source(Window window) =>
        $"gfxcapture=hwnd={window.Handle}:capture_border=1:max_framerate=30:capture_cursor=0:width=-2:height=-2,hwdownload,format=bgra";

    public string? Capture(string pngPath)
    {
        // Nothing is open yet: only what the windows will stand on.
        if (_windows.Count == 0) return EditorWindow.Ffmpeg(["-f", "lavfi", "-i", $"color=c={Desk}:s=1920x1080", "-frames:v", "1", pngPath]);
        var pictures = new List<string>();
        try
        {
            foreach (var window in _windows)
            {
                var picture = $"{pngPath}.{pictures.Count}.png";
                if (EditorWindow.Ffmpeg(["-filter_complex", Source(window), "-frames:v", "1", picture]) is { } problem) return problem;
                pictures.Add(picture);
            }
            var (width, height, slots) = Layout();
            return EditorWindow.Ffmpeg([.. pictures.SelectMany(p => new[] { "-i", p }), "-filter_complex",
                    $"color=c={Desk}:s={width}x{height},trim=end_frame=1[d0]" + string.Concat(pictures.Select((_, i) => $";[d{i}][{i}:v]overlay={slots[i].X}:{slots[i].Y}:format=rgb[d{i + 1}]")),
                    "-map", $"[d{pictures.Count}]", "-frames:v", "1", pngPath])
                ?? (File.Exists(pngPath) ? null : "ffmpeg took no picture");
        }
        finally { foreach (var picture in pictures) File.Delete(picture); }
    }

    public string? Start(string clipPath)
    {
        if (_windows.Count == 0) return "no console is open: write do console.open \"name\" \"program\" before the scene's first gesture";
        try
        {
            lock (_gate)
            {
                _clip = clipPath;
                _zeroMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                _rolling = true;
                foreach (var window in _windows) Roll(window);
            }
        }
        catch (Win32Exception) { return "ffmpeg was not found; it films the scenes"; }
        // As with an editor: the scene begins when the windows have stood still.
        var (seen, since, began) = (0, DateTime.UtcNow, DateTime.UtcNow);
        while (DateTime.UtcNow - began < TimeSpan.FromSeconds(40) && _windows.All(w => w.Camera is { HasExited: false }))
        {
            Thread.Sleep(100);
            var filmed = _windows.Sum(w => w.Filmed);
            if (filmed != seen) (seen, since) = (filmed, DateTime.UtcNow);
            else if (_windows.All(w => w.Filmed > 0) && DateTime.UtcNow - since > TimeSpan.FromSeconds(3)) return null;
        }
        var errors = string.Concat(_windows.Select(w => w.Errors));
        StopCameras();
        return "the camera did not start: " + (errors.Length > 0 ? errors : _windows.FirstOrDefault(w => w.Filmed == 0) is { } dark
            ? $"no picture came from console \"{dark.Name}\"" : "the consoles never stand still: something in them moves all the time");
    }

    private void Roll(Window window)
    {
        window.Raw = $"{_clip}.{_windows.IndexOf(window)}.raw.nut";
        (window.Filmed, window.Errors) = (0, "");
        window.Camera = EditorWindow.Camera($"{Source(window)},{SceneEncoder.Bt709},setpts=(RTCTIME-{_zeroMs}000)/(TB*1000000)", window.Raw,
            frames =>
            {
                if (window.Filmed == 0 && frames > 0) window.FirstMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                window.Filmed = frames;
            }, error => window.Errors += error);
    }

    public string? Stop(DateTimeOffset from, double seconds, IReadOnlyList<Cut> cuts)
    {
        if (!_rolling) return "the camera is not running";
        StopCameras();
        var filmed = _windows.Where(w => w.Filmed > 0).ToList();
        var (width, height, slots) = Layout();
        var length = EditorWindow.N(Math.Max(0, (from.ToUnixTimeMilliseconds() - _zeroMs) / 1000.0) + seconds + cuts.Sum(c => c.To - c.From) / 1000.0 + 1);
        var graph = $"color=c={Desk}:s={width}x{height}:r=30:d={length},{SceneEncoder.Bt709}[d0]";
        foreach (var (window, i) in filmed.Select((w, i) => (w, i)))
        {
            // A window is there from its first picture on.
            var (x, y) = slots[_windows.IndexOf(window)];
            graph += $";[{i}:v]fps=30:start_time=0,tpad=stop_mode=clone:stop_duration={length}[w{i}]" +
                $";[d{i}][w{i}]overlay={x}:{y}:enable='gte(t,{EditorWindow.N((window.FirstMs - _zeroMs) / 1000.0)})'[d{i + 1}]";
        }
        graph += $";[d{filmed.Count}]{EditorWindow.Kept(from, _zeroMs, seconds, cuts)}[v]";
        var problem = EditorWindow.Ffmpeg(["-copyts", .. filmed.SelectMany(w => new[] { "-i", w.Raw }), "-filter_complex", graph, "-map", "[v]",
            "-c:v", "libx264", "-preset", "medium", "-crf", "16", "-pix_fmt", "yuv420p", _clip]);
        if (problem is null) foreach (var window in filmed) File.Delete(window.Raw);
        return problem;
    }

    private void StopCameras()
    {
        lock (_gate)
        {
            _rolling = false;
            foreach (var window in _windows)
            {
                EditorWindow.End(window.Camera);
                window.Camera = null;
            }
        }
    }

    public void Dispose()
    {
        StopCameras();
        foreach (var window in _windows) Kill(window.Hand);
        foreach (var process in _started) Kill(process);
        // A window that a program opened may outlive it.
        foreach (var window in _windows)
            try { Kill(Process.GetProcessById((int)window.Pid)); }
            catch (ArgumentException) { }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { } // it has ended already
        process.Dispose();
    }

    private static List<(nint Handle, uint Pid)> ConsoleWindows()
    {
        var found = new List<(nint, uint)>();
        if (!OperatingSystem.IsWindows()) return found;
        EnumWindows((window, _) =>
        {
            var name = new char[40];
            if (IsWindowVisible(window) && new string(name, 0, GetClassNameW(window, name, name.Length)) == "ConsoleWindowClass")
            {
                GetWindowThreadProcessId(window, out var pid); // of the program in it
                found.Add((window, pid));
            }
            return true;
        }, 0);
        return found;
    }

    private static bool IsBelow(uint pid, uint ancestor)
    {
        for (var depth = 0; pid != 0 && depth < 20; depth++)
        {
            if (pid == ancestor) return true;
            var process = OpenProcess(0x1000, false, pid);
            if (process == 0) return false;
            var basic = new nint[6];
            var status = NtQueryInformationProcess(process, 0, basic, basic.Length * nint.Size, out _);
            CloseHandle(process);
            if (status != 0) return false;
            pid = (uint)basic[5];
        }
        return false;
    }

    // In real pixels, whatever the screen's own scale is.
    private static T InPixels<T>(Func<T> look)
    {
        var scaled = SetThreadDpiAwarenessContext(-4);
        try { return look(); }
        finally { SetThreadDpiAwarenessContext(scaled); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    private delegate bool Each(nint window, nint argument);

    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, nint argument);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, [Out] char[] name, int length);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window, ref POINT point);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint window, out RECT inside);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out RECT value, int size);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(nint process, int what, [Out] nint[] value, int size, out int written);
}
