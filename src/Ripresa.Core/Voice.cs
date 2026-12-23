using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ripresa.Core;

// Who says the narration. Kokoro and Qwen read English and are installed once by
// tools/Get-Voice.ps1; what they cannot read, or all of it when Kokoro is not
// installed, is read by the voice of the operating system. All speak on this
// machine: the text of a film not yet shown goes nowhere.
public interface IVoice
{
    // Also names the voice a file was made with: another voice, another file.
    string Name { get; }
    // Null when the text is in the file, else why not.
    string? Say(string text, string wavPath);
    // All lines at once, for a voice that takes long to get ready. A line's file is there as soon as it is said.
    string? Say(IReadOnlyList<(string Text, string WavPath)> lines, Action<string>? progress)
    {
        foreach (var (text, wavPath) in lines)
        {
            var made = Path.ChangeExtension(wavPath, ".new.wav");
            if (Say(text, made) is { } problem) return problem;
            File.Move(made, wavPath, overwrite: true);
        }
        return null;
    }
}

public sealed class KokoroVoice(string directory, string name) : IVoice
{
    // In the order the model numbers them.
    public static readonly IReadOnlyList<string> Names =
    [
        "af_alloy", "af_aoede", "af_bella", "af_heart", "af_jessica", "af_kore", "af_nicole", "af_nova", "af_river",
        "af_sarah", "af_sky", "am_adam", "am_echo", "am_eric", "am_fenrir", "am_liam", "am_michael", "am_onyx",
        "am_puck", "am_santa", "bf_alice", "bf_emma", "bf_isabella", "bf_lily", "bm_daniel", "bm_fable", "bm_george",
        "bm_lewis",
    ];

    public static string Directory => Environment.GetEnvironmentVariable("RIPRESA_VOICE") is { Length: > 0 } chosen ? chosen
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ripresa", "voice");

    private static string Program(string directory) => Path.Combine(directory, "program", "bin", "sherpa-onnx-offline-tts.exe");
    public static bool Installed(string directory) =>
        File.Exists(Program(directory)) && File.Exists(Path.Combine(directory, "model", "model.onnx"));

    // Letters of the Latin alphabet and the signs written with them.
    public static bool CanRead(string text) => text.All(c => c < 0x250 || c is >= '\u2010' and <= '\u2026');

    public string Name => "Kokoro " + name;

    public string? Say(string text, string wavPath)
    {
        string Model(string file) => Path.Combine(directory, "model", file);
        var (exit, output) = Voices.Run(Program(directory), [
            "--kokoro-model=" + Model("model.onnx"), "--kokoro-voices=" + Model("voices.bin"),
            "--kokoro-tokens=" + Model("tokens.txt"), "--kokoro-data-dir=" + Model("espeak-ng-data"),
            "--kokoro-lang=" + (name[0] == 'b' ? "en" : "en-us"), "--num-threads=4",
            "--sid=" + Names.ToList().IndexOf(name), "--output-filename=" + wavPath, text]);
        // Later versions leave out a word they do not know and say nothing of it but here.
        if (output.Split('\n').FirstOrDefault(l => l.Contains("OOV")) is { } skipped) return "a word would be left out: " + skipped.Trim();
        return exit == 0 && File.Exists(wavPath) ? null
            : "Kokoro did not speak: " + output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim();
    }
}

// Qwen3-TTS: speaks in connected phrases, and takes its time over it.
public sealed class QwenVoice(string directory, string name) : IVoice
{
    // Those of the model's speakers whose own language is English.
    public static readonly IReadOnlyList<string> Names = ["aiden", "ryan"];

    private static string Python(string directory) => OperatingSystem.IsWindows()
        ? Path.Combine(directory, "qwen", "venv", "Scripts", "python.exe") : Path.Combine(directory, "qwen", "venv", "bin", "python");
    private static string Model(string directory) => Path.Combine(directory, "qwen", "model");
    public static bool Installed(string directory) =>
        File.Exists(Python(directory)) && File.Exists(Path.Combine(Model(directory), "model.safetensors"));

    public string Name => "Qwen " + name;

    // The seed is set for each line, so a line sounds the same whichever lines are said with it.
    private const string Program = """
        import json, os, sys, time
        job = json.load(sys.stdin)
        import torch, soundfile
        from qwen_tts import Qwen3TTSModel
        torch.set_num_threads(min(8, os.cpu_count() or 1))
        model = Qwen3TTSModel.from_pretrained(job["model"], device_map="cpu", dtype=torch.float32)
        for number, line in enumerate(job["lines"], 1):
            torch.manual_seed(42)
            start = time.time()
            wavs, rate = model.generate_custom_voice(text=line["text"], language="English", speaker=job["speaker"],
                instruct="A calm, friendly product narrator. Natural, connected phrasing, at an easy pace.")
            made = line["wav"] + ".new"
            soundfile.write(made, wavs[0], rate, format="WAV", subtype="PCM_16")
            os.replace(made, line["wav"])
            print(f"RIPRESA {number}/{len(job['lines'])} said in {time.time() - start:.0f}s", flush=True)
        """;

    public string? Say(string text, string wavPath) => Say([(text, wavPath)], null);

    public string? Say(IReadOnlyList<(string Text, string WavPath)> lines, Action<string>? progress)
    {
        if (!Installed(directory)) return $"the voice '{name}' is not installed. Install it with: pwsh tools/Get-Voice.ps1 qwen";
        progress?.Invoke($"{Name} says {lines.Count} line(s). Without a graphics card this takes minutes, once for each line.");
        var start = new ProcessStartInfo(Python(directory))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // -I: nothing from the current folder or the user's own Python is loaded.
        foreach (var argument in new[] { "-I", "-X", "utf8", "-c", Program }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardInput.Write(JsonSerializer.Serialize(new
        {
            model = Model(directory), speaker = name, lines = lines.Select(l => new { text = l.Text, wav = l.WavPath }),
        }));
        process.StandardInput.Close();
        while (process.StandardOutput.ReadLine() is { } said)
            if (said.StartsWith("RIPRESA ")) progress?.Invoke("  line " + said[8..]);
        process.WaitForExit();
        return process.ExitCode == 0 ? null
            : "Qwen did not speak: " + errors.Result.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim();
    }
}

public sealed class SystemVoice : IVoice
{
    public string Name => "the system's voice";

    public string? Say(string text, string wavPath)
    {
        // Windows PowerShell has the speech of Windows; the text goes by the environment, so nothing in it is a command.
        const string windows = """
            Add-Type -AssemblyName System.Speech
            $voice = New-Object System.Speech.Synthesis.SpeechSynthesizer
            $culture = if ($env:RIPRESA_SAY -match '[\u3040-\u30ff\u4e00-\u9fff]') { 'ja-JP' } else { 'en-US' }
            $voice.SelectVoiceByHints('NotSet', 'NotSet', 0, [Globalization.CultureInfo]$culture)
            if ($voice.Voice.Culture.Name -ne $culture) { [Console]::Error.WriteLine("no voice for $culture"); exit 1 }
            $voice.SetOutputToWaveFile($env:RIPRESA_WAV)
            $voice.Speak($env:RIPRESA_SAY)
            $voice.Dispose()
            """;
        var ways = OperatingSystem.IsWindows()
            ? new (string, string[])[] { ("powershell.exe", ["-NoProfile", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(windows))]) }
            : [("say", ["-o", wavPath, "--data-format=LEI16@22050", text]), ("espeak-ng", ["-w", wavPath, text]), ("espeak", ["-w", wavPath, text])];
        var problem = "there is no voice on this system";
        foreach (var (file, arguments) in ways)
            try
            {
                var (exit, output) = Voices.Run(file, arguments, ("RIPRESA_SAY", text), ("RIPRESA_WAV", wavPath));
                if (exit == 0 && File.Exists(wavPath)) return null;
                problem = $"{file}: {output.Trim()}";
            }
            catch (System.ComponentModel.Win32Exception) { /* not installed: the next one */ }
        return problem;
    }
}

public sealed class Narrator(string? name, string? directory = null)
{
    public static readonly IReadOnlyList<string> Names = [.. QwenVoice.Names, .. KokoroVoice.Names];

    private readonly string _directory = directory ?? KokoroVoice.Directory;
    private readonly HashSet<string> _spokenBy = [];
    public IReadOnlyCollection<string> SpokenBy => _spokenBy;

    private IVoice VoiceFor(string text) =>
        !KokoroVoice.CanRead(text) ? new SystemVoice()
        : name is not null && QwenVoice.Names.Contains(name) ? new QwenVoice(_directory, name)
        : KokoroVoice.Installed(_directory) ? new KokoroVoice(_directory, name ?? "af_heart")
        : new SystemVoice();

    // Where each line is, in the order given, or why it is not. A line already
    // said in this folder by the same voice is not said again.
    public IReadOnlyList<(string? WavPath, string? Problem)> Say(IReadOnlyList<string> texts, string folder, Action<string>? progress = null)
    {
        var lines = texts.Select(text => (Text: text, Voice: VoiceFor(text))).Select(l => (l.Text, l.Voice, Wav: FileOf(l.Voice, l.Text, folder))).ToList();
        var problems = new Dictionary<string, string>();
        foreach (var group in lines.Where(l => !File.Exists(l.Wav)).DistinctBy(l => l.Wav).GroupBy(l => l.Voice.Name))
            if (group.First().Voice.Say([.. group.Select(l => (l.Text, l.Wav))], progress) is { } problem) problems[group.Key] = problem;
        return [.. lines.Select(l =>
        {
            if (!File.Exists(l.Wav)) return ((string?)null, (string?)problems.GetValueOrDefault(l.Voice.Name, "no sound was made"));
            _spokenBy.Add(l.Voice.Name);
            return (l.Wav, null);
        })];
    }

    public static string FileOf(IVoice voice, string text, string folder) => Path.Combine(folder,
        $"voice-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(voice.Name + "\n" + text)))[..12].ToLowerInvariant()}.wav");

    public static double Seconds(string wavPath)
    {
        var bytes = File.ReadAllBytes(wavPath);
        for (var at = 12; at + 8 <= bytes.Length;)
        {
            var size = BitConverter.ToUInt32(bytes, at + 4);
            if (bytes.AsSpan(at, 4).SequenceEqual("data"u8))
                return Math.Min(size, bytes.Length - at - 8) / (double)BitConverter.ToUInt32(bytes, 28);
            at += 8 + (int)size + (int)(size & 1);
        }
        throw new InvalidDataException("not a sound file: " + wavPath);
    }
}

internal static class Voices
{
    public static (int Exit, string Output) Run(string file, IEnumerable<string> arguments, params (string Name, string Value)[] environment)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        foreach (var (name, value) in environment) start.Environment[name] = value;
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        if (!process.WaitForExit(120_000)) { process.Kill(entireProcessTree: true); return (-1, "no answer after two minutes"); }
        return (process.ExitCode, output.Result + error.Result);
    }
}
