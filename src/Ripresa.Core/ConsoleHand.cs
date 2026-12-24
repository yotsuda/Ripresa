using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Ripresa.Core;

// The hand and the eyes in one console window (Windows). A process can be attached to
// one console only, so there is a process for each: `ripresa console-hand <pid>`,
// which takes requests as lines of JSON and answers each with one.
public static class ConsoleHand
{
    public sealed record Request(string Do, string? Text = null, int Columns = 0, int Rows = 0, int FontHeight = 0);
    public sealed record Answer(string? Problem, IReadOnlyList<string>? Lines = null);

    public static int Serve(uint pid)
    {
        if (!OperatingSystem.IsWindows()) return 1;
        // The pipes stay what they are; only the console is another one from here on.
        using var requests = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var answers = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        FreeConsole();
        var attached = AttachConsole(pid);
        SetConsoleCtrlHandler(0, true);          // Ctrl+C there is not meant for this process
        while (requests.ReadLine() is { } line)
        {
            Answer answer;
            try
            {
                var request = JsonSerializer.Deserialize<Request>(line)!;
                answer = !attached ? new("the console is gone") : request.Do switch
                {
                    "size" => new(Size(request)),
                    "type" => new(Type(request.Text!)),
                    "press" => new(Press(request.Text!)),
                    _ => new(null, Read()),
                };
            }
            catch (Exception ex) { answer = new(ex.Message); }
            answers.WriteLine(JsonSerializer.Serialize(answer));
        }
        return 0;
    }

    // As large as asked for, in the largest font up to the one asked for that the screen has room for.
    private static string? Size(Request to)
    {
        // In a Japanese code page a console takes no other font than a Japanese one, whose \ is a yen sign.
        SetConsoleCP(65001);
        SetConsoleOutputCP(65001);
        var screen = Open("CONOUT$");
        try
        {
            for (var height = to.FontHeight; height >= 10; height--)
            {
                var font = new FONT { Size = (uint)Marshal.SizeOf<FONT>(), Y = (short)height, Family = 54, Weight = 400, Face = "Cascadia Mono" };
                SetCurrentConsoleFontEx(screen, false, ref font);
                var largest = GetLargestConsoleWindowSize(screen);
                if ((largest & 0xffff) < to.Columns || largest >> 16 < to.Rows) continue;
                // The window may never be larger than the buffer, not even for a moment.
                var tiny = new RECT();
                SetConsoleWindowInfo(screen, true, ref tiny);
                if (!SetConsoleScreenBufferSize(screen, to.Rows << 16 | to.Columns)) return "the console does not take the size";
                var all = new RECT { Right = (short)(to.Columns - 1), Bottom = (short)(to.Rows - 1) };
                return SetConsoleWindowInfo(screen, true, ref all) ? null : "the console window does not take the size";
            }
            return $"the screen has no room for a console of {to.Columns}x{to.Rows}";
        }
        finally { CloseHandle(screen); }
    }

    private static List<string> Read()
    {
        var screen = Open("CONOUT$");            // anew: a program may have changed to another buffer
        try
        {
            if (!GetConsoleScreenBufferInfo(screen, out var info)) return [];
            var lines = new List<string>();
            var width = info.Window.Right - info.Window.Left + 1;
            var characters = new char[width];
            for (int y = info.Window.Top; y <= info.Window.Bottom; y++)
            {
                ReadConsoleOutputCharacterW(screen, characters, (uint)width, y << 16 | (ushort)info.Window.Left, out var read);
                lines.Add(new string(characters, 0, (int)read));
            }
            return lines;
        }
        finally { CloseHandle(screen); }
    }

    private static string? Type(string text)
    {
        foreach (var c in text)
        {
            var key = VkKeyScanW(c);
            if (Send((ushort)(key == -1 ? 0 : key & 0xff), c, key != -1 && (key & 0x100) != 0 ? 0x10u : 0) is { } problem) return problem;
        }
        return null;
    }

    private static readonly Dictionary<string, (ushort Key, char Character, uint State)> Keys = new()
    {
        ["enter"] = (13, '\r', 0), ["tab"] = (9, '\t', 0), ["escape"] = (27, '\x1b', 0), ["backspace"] = (8, '\b', 0),
        ["delete"] = (0x2e, '\0', 0x100), ["up"] = (0x26, '\0', 0x100), ["down"] = (0x28, '\0', 0x100), ["left"] = (0x25, '\0', 0x100),
        ["right"] = (0x27, '\0', 0x100), ["home"] = (0x24, '\0', 0x100), ["end"] = (0x23, '\0', 0x100), ["space"] = (0x20, ' ', 0),
    };

    // Whether a key named in a storyboard can be pressed in a console.
    public static bool Knows(string key) => Find(key) is not null;

    private static (ushort Key, char Character, uint State)? Find(string name)
    {
        var parts = name.ToLowerInvariant().Replace(" ", "").Split('+');
        if (parts.Length == 1) return Keys.TryGetValue(parts[0], out var known) ? known : null;
        return parts is ["ctrl", [>= 'a' and <= 'z' and var letter]]
            ? ((ushort)char.ToUpperInvariant(letter), (char)(letter - 'a' + 1), 8) : null;
    }

    private static string? Press(string name) =>
        Find(name) is not { } key ? $"\"{name}\" cannot be pressed in a console" : Send(key.Key, key.Character, key.State);

    private static string? Send(ushort key, char character, uint state)
    {
        var input = Open("CONIN$");
        try
        {
            var scan = (ushort)MapVirtualKeyW(key, 0);
            var both = new[] { 1, 0 }.Select(down => new INPUT { Type = 1, Down = down, Repeat = 1, Key = key, Scan = scan, Character = character, State = state }).ToArray();
            return WriteConsoleInputW(input, both, 2, out _) ? null : "the console takes no input";
        }
        finally { CloseHandle(input); }
    }

    private static nint Open(string name) => CreateFileW(name, 0xC0000000, 3, 0, 3, 0, 0);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FONT
    {
        public uint Size, Index;
        public short X, Y;
        public uint Family, Weight;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Face;
    }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public short Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct INFO { public short Width, Height, CursorX, CursorY; public ushort Attributes; public RECT Window; public short MaxWidth, MaxHeight; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public ushort Type, Padding; public int Down; public ushort Repeat, Key, Scan, Character; public uint State; }

    [DllImport("kernel32.dll")] private static extern bool FreeConsole();
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(nint handler, bool add);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleCP(uint page);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleOutputCP(uint page);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool SetCurrentConsoleFontEx(nint screen, bool maximum, ref FONT font);
    // A COORD goes by value, as one number: y in the upper half.
    [DllImport("kernel32.dll")] private static extern uint GetLargestConsoleWindowSize(nint screen);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleScreenBufferSize(nint screen, int size);
    [DllImport("kernel32.dll")] private static extern bool SetConsoleWindowInfo(nint screen, bool absolute, ref RECT window);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleScreenBufferInfo(nint screen, out INFO info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool ReadConsoleOutputCharacterW(nint screen, [Out] char[] text, uint length, int at, out uint read);
    [DllImport("kernel32.dll")] private static extern bool WriteConsoleInputW(nint input, INPUT[] records, uint count, out uint written);
    [DllImport("user32.dll")] private static extern short VkKeyScanW(char character);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);
}
