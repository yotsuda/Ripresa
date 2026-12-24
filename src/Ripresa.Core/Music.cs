using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ripresa.Core;

// `music "file" license "..." volume -3dB`. The file is a recording or a Lily#
// score (.lys), which lysc plays through a sound font. Volume is against the
// usual level, which is measured: a loud recording and a soft one are heard alike.
public sealed record Music(string File, double Volume = 0, double Seconds = 0, double Loudness = Music.Full)
{
    public const double Full = -16;      // LUFS: a film's loudness (web video)
    public const double UnderVoice = 14; // dB below the voice, where nobody speaks

    public static Music? Of(Clause? clause)
    {
        if (clause?.FirstString is not { } file) return null;
        var words = Regex.Replace(clause.RestText, "\"(?:[^\"\\\\]|\\\\.)*\"", "");
        var volume = Regex.Match(words, @"\bvolume\s*([+-]?)\s*(\d+(?:\.\d+)?)\s*dB");
        return new Music(file, volume.Success
            ? double.Parse(volume.Groups[1].Value + volume.Groups[2].Value, CultureInfo.InvariantCulture) : 0);
    }

    // It begins again when it ends, unless the film is all but over: a last
    // chord may ring out, and nothing begins only to be cut off.
    public int Plays(double total) => Seconds <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((total - 5) / Seconds));

    public double Gain(bool underVoice) => Full - (underVoice ? UnderVoice : 0) + Volume - Loudness;

    // The file as it is to be mixed: a score is played first (kept by its content
    // in `folder`), and how long and how loud it is, is measured.
    public (Music? Music, string? Problem) Prepare(string storyboardDir, string folder, Action<string> say)
    {
        var path = Path.GetFullPath(Path.Combine(storyboardDir, File));
        if (!System.IO.File.Exists(path)) return (null, $"no such file: {path}");
        if (Path.GetExtension(path).Equals(".lys", StringComparison.OrdinalIgnoreCase))
        {
            var (wav, problem) = LilySound.Play(path, folder, say);
            if (wav is null) return (null, problem);
            path = wav;
        }
        try
        {
            var heard = Processes.Run("ffmpeg", ["-hide_banner", "-nostdin", "-i", path, "-vn", "-af", "ebur128", "-f", "null", "-"], TimeSpan.FromMinutes(5));
            var loudness = Regex.Matches(heard.Error, @"I:\s+(-?\d+(?:\.\d+)?) LUFS");
            // Of its lines of progress (time=...) the last one says how much there was.
            var time = Regex.Matches(heard.Error, @"time=(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (heard.ExitCode != 0 || loudness.Count == 0 || time.Count == 0) return (null, $"ffmpeg cannot read it: {path}");
            double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
            var last = time[^1].Groups;
            var loud = Number(loudness[^1].Groups[1].Value);
            if (loud <= -69) return (null, $"nothing is heard in it: {path}");
            return (this with { File = path, Loudness = loud,
                Seconds = Number(last[1].Value) * 3600 + Number(last[2].Value) * 60 + Number(last[3].Value) }, null);
        }
        catch (System.ComponentModel.Win32Exception) { return (null, "ffmpeg not found"); }
    }
}

// Lily# (https://github.com/yotsuda/LilySharp) is not part of Ripresa: its program
// and its sound font are looked for where its VS Code extensions put them.
public static class LilySound
{
    private static string Extensions => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vscode", "extensions");

    // Of several versions the newest: 0.20.0 comes after 0.4.0.
    public static string? Newest(IEnumerable<string> folders) => folders
        .Select(f => (Folder: f, Match: Regex.Match(Path.GetFileName(f), @"-(\d+(?:\.\d+)+)")))
        .Where(f => f.Match.Success)
        .OrderByDescending(f => Version.Parse(f.Match.Groups[1].Value)).Select(f => f.Folder).FirstOrDefault();

    private static string? InExtension(string pattern, Func<string, string?> find) =>
        Directory.Exists(Extensions)
            && Newest(Directory.EnumerateDirectories(Extensions, pattern).Where(d => find(d) is not null)) is { } folder
            ? find(folder) : null;

    private static string? Lysc()
    {
        if (Environment.GetEnvironmentVariable("RIPRESA_LYSC") is { Length: > 0 } chosen) return chosen;
        var name = OperatingSystem.IsWindows() ? "lysc.exe" : "lysc";
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists)
            ?? InExtension("yotsuda.lilysharp-*", d => Path.Combine(d, "server", name) is var file && File.Exists(file) ? file : null);
    }

    private static string? SoundFont() =>
        Environment.GetEnvironmentVariable("LILYSHARP_SOUNDFONT") is { Length: > 0 } chosen ? chosen
        : InExtension("yotsuda.lilysharp-soundfont-*", d => Path.Combine(d, "soundfont") is var folder && Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.sf?").FirstOrDefault() : null);

    public static (string? Wav, string? Problem) Play(string score, string folder, Action<string> say)
    {
        if (Lysc() is not { } lysc)
            return (null, "a .lys score needs Lily#: install its VS Code extension (yotsuda.lilysharp), or name lysc in RIPRESA_LYSC");
        if (SoundFont() is not { } font)
            return (null, "a .lys score needs a sound font: install the extension yotsuda.lilysharp-soundfont, or name one in LILYSHARP_SOUNDFONT");
        var key = string.Join("\n", Takes.Hash(File.ReadAllText(score)), lysc, File.GetLastWriteTimeUtc(lysc).Ticks, font);
        var wav = Path.Combine(folder, $"music-{Takes.Hash(key)[..12]}.wav");
        if (File.Exists(wav)) return (wav, null);

        say($"playing {Path.GetFileName(score)} with Lily#");
        var making = Path.Combine(folder, "music-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(making);
            var played = Processes.Run(lysc, ["wav", "--soundfont", font, "-d", making, score], TimeSpan.FromMinutes(10));
            var made = Path.Combine(making, Path.GetFileNameWithoutExtension(score) + ".wav");
            if (played.ExitCode != 0 || !File.Exists(made))
                return (null, "Lily# did not play it: " + (played.Error + played.Output).Trim());
            File.Move(made, wav, overwrite: true);
            return (wav, null);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (null, $"{lysc}: {ex.Message}"); }
        finally { if (Directory.Exists(making)) Directory.Delete(making, recursive: true); }
    }
}
