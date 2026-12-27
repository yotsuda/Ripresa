using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text;
using Ripresa.Core;

// ripresa check   <file.ripresa>            resident check, exit 1 on errors
// ripresa preview <file.ripresa> [out.html]  storyboard / timeline preview
// ripresa shoot   <file.ripresa> --out <dir> [--dry-run]
//                 [--adapter filesystem|soro|lily|kakiwari|suonatore] [--soro-cli <path>] [--lysc-cli <path>] [--kakiwari-cli <path>]
//                 compile the capture plan and shoot it; writes plan.json
//                 and events.jsonl into <dir>. A real shoot works on a
//                 sandbox copy of the storyboard folder, never the original.

// The hand in a console window being filmed; the recorder starts it.
if (args is ["console-hand", var consolePid]) return ConsoleHand.Serve(uint.Parse(consolePid));

if (args.Length >= 1 && args[0] == "new")
{
    // ripresa new <template> [out.ripresa]
    if (args.Length < 2 || !Templates.All.TryGetValue(args[1], out var template))
    {
        Console.Error.WriteLine("usage: ripresa new <" +
            string.Join("|", Templates.All.Keys) + "> [out.ripresa]");
        return 2;
    }
    if (args.Length >= 3)
    {
        if (File.Exists(args[2]))
        {
            Console.Error.WriteLine($"{args[2]} already exists; not overwriting.");
            return 1;
        }
        File.WriteAllText(args[2], template + "\n");
        Console.WriteLine(args[2]);
    }
    else Console.WriteLine(template);
    return 0;
}

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: ripresa check|preview|cues|shoot|render|record|verify|inspect|new ...");
    return 2;
}

var text = File.ReadAllText(args[1]);
var tree = Parser.Parse(text);
var diags = Check.Run(tree);

switch (args[0])
{
    case "check":
        foreach (var d in diags)
        {
            var (line, col) = tree.LineColumn(d.Start);
            Console.WriteLine($"{args[1]}:{line + 1}:{col + 1}: {d.Severity.ToString().ToLowerInvariant()} {d.Code}: {d.Message}");
        }
        Console.WriteLine(diags.Count == 0 ? "check passed." : $"{diags.Count} diagnostic(s).");
        return diags.Any(d => d.Severity == Severity.Error) ? 1 : 0;

    case "preview":
        var html = Preview.Render(Model.Build(tree), diags);
        if (args.Length >= 3) { File.WriteAllText(args[2], html); Console.WriteLine(args[2]); }
        else Console.WriteLine(html);
        return 0;

    case "cues":
    {
        // ripresa cues <file> [--frames <dir>] [--format <name>] [--tempo <n>] [--beats <n>]
        // When what happens, and the bars that lead from cue to cue: for who writes the music.
        string? framesDir = null, formatName = null;
        var (tempo, beats) = (100.0, 4);
        for (var i = 2; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : "";
            if (args[i] == "--frames" && Directory.Exists(value)) framesDir = value;
            else if (args[i] == "--format" && value.Length > 0) formatName = value;
            else if (args[i] == "--tempo" && double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out tempo) && tempo is >= 30 and <= 300) { }
            else if (args[i] == "--beats" && int.TryParse(value, out beats) && beats is >= 1 and <= 16) { }
            else { Console.Error.WriteLine($"cannot use '{args[i]} {value}'. usage: ripresa cues <file> [--frames <dir>] [--format <name>] [--tempo 30..300] [--beats 1..16]"); return 2; }
            i++;
        }
        var storyboard = Model.Build(tree);
        var declared = storyboard.Film?.Formats ?? [];
        if (formatName is not null && !declared.Any(f => f.Name == formatName)) { Console.Error.WriteLine($"no such format '{formatName}'"); return 2; }
        // Music is for a format that is heard.
        formatName ??= (declared.FirstOrDefault(f => !f.Silent) ?? declared.FirstOrDefault())?.Name;
        Console.WriteLine(Cues.Report(storyboard, formatName, framesDir, tempo, beats));
        return 0;
    }

    case "shoot":
    {
        if (diags.Any(d => d.Severity == Severity.Error))
        {
            Console.Error.WriteLine("check has errors; not filming.");
            return 1;
        }
        var outDir = "ripresa-out";
        var dryRun = false;
        var adapterName = "filesystem";
        var soroCli = "soro";
        var lyscCli = "lysc";
        var kakiwariCli = "kakiwari";
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--dry-run") dryRun = true;
            else if (args[i] == "--adapter" && i + 1 < args.Length) adapterName = args[++i];
            else if (args[i] == "--soro-cli" && i + 1 < args.Length) soroCli = args[++i];
            else if (args[i] == "--lysc-cli" && i + 1 < args.Length) lyscCli = args[++i];
            else if (args[i] == "--kakiwari-cli" && i + 1 < args.Length) kakiwariCli = args[++i];
            else { Console.Error.WriteLine($"unknown option '{args[i]}'"); return 2; }
        }
        Directory.CreateDirectory(outDir);
        var plan = CapturePlanner.Compile(Model.Build(tree));
        File.WriteAllText(Path.Combine(outDir, "plan.json"), plan.ToJson());
        var storyboardDir = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
        ICaptureAdapter adapter;
        if (dryRun)
        {
            adapter = new DryRunAdapter(storyboardDir);
        }
        else
        {
            var sandbox = Path.Combine(Path.GetFullPath(outDir), "sandbox");
            Sandbox.CopyTree(storyboardDir, sandbox, outDir);
            File.WriteAllText(Path.Combine(outDir, "plan.json"), plan.ToJson(sandbox));
            adapter = MakeAdapter(adapterName, sandbox, Model.Build(tree).Film, soroCli, lyscCli, kakiwariCli);
        }
        var run = CaptureRunner.Run(plan, adapter);
        File.WriteAllText(Path.Combine(outDir, "events.jsonl"), run.ToJsonLines() + "\n");
        File.WriteAllText(Path.Combine(outDir, "storyboard.sha256"),
            Freshness.StoryboardHash(File.ReadAllText(args[1])) + "\n");
        foreach (var e in run.Events)
            Console.WriteLine($"{(e.Ok ? "ok  " : "FAIL")} [{e.Scene}] {e.Kind} {e.Action} {e.Text} -- {e.Message}");
        Console.WriteLine(run.Completed
            ? $"shoot complete: {run.Events.Count} events in {outDir}/events.jsonl"
            : $"shoot stopped at event {run.Events.Count} of {plan.Steps.Count}; see {outDir}/events.jsonl");
        return run.Completed ? 0 : 1;
    }


    case "verify":
    {
        // Freshness: re-shoot against the current product and compare with
        // the baseline events recorded when the video was made. Exit 0 when
        // fresh, 1 when scenes are stale (CI can fail on a stale video).
        string? baselinePath = null;
        var adapterName = "filesystem";
        var soroCli = "soro";
        var lyscCli = "lysc";
        var kakiwariCli = "kakiwari";
        var dryRun = false;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--baseline" && i + 1 < args.Length) baselinePath = args[++i];
            else if (args[i] == "--adapter" && i + 1 < args.Length) adapterName = args[++i];
            else if (args[i] == "--soro-cli" && i + 1 < args.Length) soroCli = args[++i];
            else if (args[i] == "--lysc-cli" && i + 1 < args.Length) lyscCli = args[++i];
            else if (args[i] == "--kakiwari-cli" && i + 1 < args.Length) kakiwariCli = args[++i];
            else if (args[i] == "--dry-run") dryRun = true;
            else { Console.Error.WriteLine($"unknown option '{args[i]}'"); return 2; }
        }
        if (baselinePath is null)
        {
            Console.Error.WriteLine("usage: ripresa verify <file> --baseline <events.jsonl> [--adapter filesystem|soro] [--dry-run]");
            return 2;
        }
        var baseline = Freshness.ReadEvents(File.ReadAllText(baselinePath));
        var plan = CapturePlanner.Compile(Model.Build(tree));
        var storyboardDir = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
        ICaptureAdapter adapter;
        string? sandbox = null;
        if (dryRun)
        {
            adapter = new DryRunAdapter(storyboardDir);
        }
        else
        {
            sandbox = Path.Combine(Path.GetTempPath(),
                "ripresa-verify-" + Guid.NewGuid().ToString("N"));
            Sandbox.CopyTree(storyboardDir, sandbox);
            adapter = MakeAdapter(adapterName, sandbox, Model.Build(tree).Film, soroCli, lyscCli, kakiwariCli);
        }
        var run = CaptureRunner.Run(plan, adapter, keepGoing: true);
        if (sandbox is not null)
            try { Directory.Delete(sandbox, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Console.Error.WriteLine($"the sandbox could not be deleted: {sandbox} ({ex.Message})"); }
        var baselineHashPath = Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(baselinePath))!, "storyboard.sha256");
        var report = Freshness.Compare(baseline, run.Events,
            File.Exists(baselineHashPath) ? File.ReadAllText(baselineHashPath).Trim() : null,
            Freshness.StoryboardHash(File.ReadAllText(args[1])));
        Console.WriteLine(report.ToText());
        if (!report.Fresh)
            Console.WriteLine("re-shoot only: " +
                string.Join(", ", report.Stale.Select(s => s.Scene)));
        return report.Fresh ? 0 : 1;
    }


    case "inspect":
    {
        string? framesArg = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--frames" && i + 1 < args.Length) framesArg = args[++i];
            else { Console.Error.WriteLine($"unknown option '{args[i]}'"); return 2; }
        }
        if (framesArg is null)
        {
            Console.Error.WriteLine("usage: ripresa inspect <file> --frames <dir>");
            return 2;
        }
        var (findings, error) = FrameInspector.Inspect(
            Model.Build(tree), framesArg, new TesseractOcr());
        if (error is not null) { Console.Error.WriteLine(error); return 2; }
        foreach (var f in findings)
            Console.WriteLine($"{f.Kind} [{f.Scene}] {f.Detail}");
        Console.WriteLine(findings.Count == 0
            ? "inspect clean: no secrets, personal data, or invisible claim numbers."
            : $"inspect found {findings.Count} issue(s).");
        return findings.Count == 0 ? 0 : 1;
    }

    case "render":
    {
        if (diags.Any(d => d.Severity == Severity.Error))
        {
            Console.Error.WriteLine("check has errors; not rendering.");
            return 1;
        }
        var outDir = "ripresa-out";
        string? eventsPath = null;
        string? screenshotsDir = null;
        string? formatName = null;
        var withGif = false;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
            else if (args[i] == "--events" && i + 1 < args.Length) eventsPath = args[++i];
            else if (args[i] == "--frames" && i + 1 < args.Length) screenshotsDir = args[++i];
            else if (args[i] == "--format" && i + 1 < args.Length) formatName = args[++i];
            else if (args[i] == "--gif") withGif = true;
            else { Console.Error.WriteLine($"unknown option '{args[i]}'"); return 2; }
        }
        var events = eventsPath is null ? [] : Freshness.ReadEvents(File.ReadAllText(eventsPath));
        var encodeFailed = false;
        var board = Model.Build(tree);
        var formats = formatName == "all"
            ? board.Film?.Formats.ToList() ?? []
            : board.Film?.Formats.Where(f => f.Name == formatName).ToList() ?? [];
        if (formatName is not null && formats.Count == 0)
        {
            Console.Error.WriteLine($"no such format '{formatName}'");
            return 2;
        }
        if (formats.Count == 0) formats = [new FilmFormat("default", "16:9", null, true)];
        foreach (var format in formats)
        {
        var (W, H) = format.Size;
        var formatOutDir = formats.Count > 1 ? Path.Combine(outDir, format.Name) : outDir;
        Directory.CreateDirectory(formatOutDir);
        var timeline = Renderer.Compile(board, events, screenshotsDir,
            format.Name == "default" ? null : format.Name);
        Console.WriteLine($"format {format.Name} {format.Aspect} {W}x{H}: {timeline.Scenes.Count} scenes, {timeline.TotalSeconds:0.#}s");
        var framesDir = Path.Combine(formatOutDir, "frames");
        Directory.CreateDirectory(framesDir);
        File.WriteAllText(Path.Combine(formatOutDir, "timeline.json"), timeline.ToJson());
        File.WriteAllText(Path.Combine(formatOutDir, "preview.html"), Renderer.PreviewHtml(timeline));
        var encoder = new SceneEncoder(W, H, framesDir, CaptionFont(), LatinFont());
        for (var i = 0; i < timeline.Scenes.Count; i++)
            File.WriteAllText(Path.Combine(framesDir, $"{i:D2}-{timeline.Scenes[i].Name}.svg"),
                Renderer.FrameSvg(timeline, timeline.Scenes[i], W, H));
        var mp4 = Path.GetFullPath(Path.Combine(formatOutDir, VideoManifest.NameFor(timeline.Film, format.Name) + ".mp4"));
        var gif = Path.GetFullPath(Path.Combine(formatOutDir, VideoManifest.NameFor(timeline.Film, format.Name) + ".gif"));
        // Audio for narrated formats: TTS per voice line at its scene
        // start, music ducked underneath, loudness normalised. Silent
        // formats stay silent. Missing TTS is said out loud.
        var audioFilter = "";
        var audioArgs = "";
        var audioMap = "";
        if (!format.Silent)
        {
            var plan = AudioPlanner.Plan(board, format.Name, screenshotsDir);
            if (plan.HasAudio)
            {
                // The music first: what is wrong with it is said before the voices, which take long.
                Music? music = null;
                if (plan.Music is { } wanted)
                {
                    (music, var musicProblem) = wanted.Prepare(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,
                        Path.GetFullPath(framesDir), Console.WriteLine);
                    if (music is null)
                    {
                        Console.Error.WriteLine($"music \"{wanted.File}\": {musicProblem}");
                        return 1;
                    }
                }
                var sounds = new List<Sound>();
                foreach (var sound in plan.Sounds)
                {
                    var (source, problem) = sound.Source.Prepare(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,
                        Path.GetFullPath(framesDir), Console.WriteLine);
                    if (source is null)
                    {
                        Console.Error.WriteLine($"play \"{sound.Source.File}\": {problem}");
                        return 1;
                    }
                    sounds.Add(sound with { Source = source });
                }
                var audioInputs = new StringBuilder();
                var lines = new List<VoiceLine>();
                var lengths = new List<double>();
                var narrator = new Narrator(board.Film?.Narrator);
                var said = narrator.Say([.. plan.Lines.Select(l => l.Text)], Path.GetFullPath(framesDir), Console.WriteLine);
                foreach (var (line, (wav, voiceError)) in plan.Lines.Zip(said))
                {
                    if (wav is null)
                    {
                        // Who asked for a voice by name does not want the film without it.
                        if (board.Film?.Narrator is not null)
                        {
                            Console.Error.WriteLine($"narration: scene '{line.Scene}' not spoken: {voiceError}");
                            return 1;
                        }
                        Console.WriteLine($"warning: narration for scene '{line.Scene}' not spoken: {voiceError}");
                        continue;
                    }
                    audioInputs.Append($"-i \"{wav}\" ");
                    lines.Add(line);
                    lengths.Add(Narrator.Seconds(wav));
                }
                var (settled, tooLong) = AudioPlanner.Settle(lines, lengths);
                if (tooLong.Count > 0)
                {
                    foreach (var problem in tooLong) Console.Error.WriteLine("narration: " + problem);
                    return 1;
                }
                for (var i = 0; i < settled.Count; i++)
                    Console.WriteLine(FormattableString.Invariant($"voice {settled[i].StartSeconds,6:0.00}s +{lengths[i]:0.00}s \"{settled[i].Text}\""));
                foreach (var (sound, written) in sounds.Zip(plan.Sounds))
                    Console.WriteLine(FormattableString.Invariant($"play  {sound.StartSeconds,6:0.00}s +{sound.Seconds:0.00}s {written.Source.File} from {sound.From:0.##}s"));
                if (narrator.SpokenBy.Count > 0) Console.WriteLine("spoken by " + string.Join(", ", narrator.SpokenBy));
                if (music is not null) audioInputs.Append($"-i \"{music.File}\" ");
                foreach (var sound in sounds) audioInputs.Append($"-i \"{sound.Source.File}\" ");
                var effective = new AudioPlan(settled, music) { Sounds = sounds };
                if (effective.HasAudio)
                {
                    var graph = AudioPlanner.FilterGraph(effective,
                        timeline.TotalSeconds, 1);
                    audioArgs = audioInputs.ToString();
                    audioFilter = $"-filter_complex \"{graph}\" ";
                    // The picture sets the length: narration that ends early must not cut it.
                    audioMap = FormattableString.Invariant($" -map \"[aout]\" -c:a aac -b:a 192k -ar 48000 -ac 2 -t {timeline.TotalSeconds:0.###}");
                    Console.WriteLine($"audio: {lines.Count} narration line(s)" +
                        (music is not null ? $", music {Path.GetFileName(plan.Music!.File)}" + (lines.Count > 0 ? " under the voice" : "") : "") +
                        ", loudnorm -16 LUFS");
                }
            }
        }
        File.Delete(VideoManifest.PathFor(mp4)); // until the new video is complete, there is none
        var encoded = false;
        var ffmpegFound = FfmpegVersion() is not null;
        if (FfmpegVersion() is { } version)
        {
            // The pictures scene by scene, only what looks different; then all of it with the sound.
            var parts = new SceneParts(encoder, timeline, Path.Combine(formatOutDir, "parts", format.Name), version,
                arguments => RunFfmpeg(arguments, out _)).Make(Console.WriteLine);
            encoded = parts is not null
                && RunFfmpeg($"-y -f concat -safe 0 -i \"{parts}\" {audioArgs}{audioFilter}-map 0:v{audioMap} -c:v copy -movflags +faststart \"{mp4}\"", out _)
                && (!withGif || RunFfmpeg($"-y -i \"{mp4}\" -filter_complex \"[0:v]fps=8,scale='min(800,iw)':-1:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=none:diff_mode=rectangle[v]\" -map \"[v]\" -loop 0 \"{gif}\"", out _));
        }
        encodeFailed |= !encoded && ffmpegFound;
        if (encoded)
        {
            string? withMp3 = null;
            if (audioMap.Length > 0)
            {
                withMp3 = Path.ChangeExtension(mp4, ".preview.mp4");
                if (!RunFfmpeg($"-y -i \"{mp4}\" -c:v copy -c:a libmp3lame \"{withMp3}\"", out _)) withMp3 = null;
            }
            new VideoManifest(timeline.Film, format.Name, Freshness.StoryboardHash(text),
                Path.GetFileName(mp4), Path.GetFileName(withMp3)).Write(mp4);
        }
        if (encoded && format.MaxBytes is { } budget)
            foreach (var output in withGif ? new[] { mp4, gif } : [mp4])
                if (new FileInfo(output).Length > budget)
                    Console.WriteLine($"warning: {Path.GetFileName(output)} is " +
                        $"{new FileInfo(output).Length / 1024 / 1024.0:0.0}MB, over the {budget / 1024 / 1024}MB budget of format '{format.Name}'. " +
                        "Shorten scenes, lower fps, or raise the budget deliberately.");
        Console.WriteLine(encoded
            ? $"encoded: {mp4} ({new FileInfo(mp4).Length / 1024} KB)" + (withGif ? $", {gif} ({new FileInfo(gif).Length / 1024} KB)"
                : File.Exists(gif) ? $"\n{gif} is of an earlier film; --gif makes it anew" : "")
            : ffmpegFound
            ? "ffmpeg failed (its message is above); no video for this format."
            : "ffmpeg not found; timeline, preview and frames are ready to encode elsewhere.");
        }
        return encodeFailed ? 1 : 0;
    }

    case "record":
        return Record(args[1..]);

    default:
        Console.Error.WriteLine($"unknown command '{args[0]}'");
        return 2;
}

static ICaptureAdapter MakeAdapter(string name, string sandbox, Film? film,
    string soroCli, string lyscCli, string kakiwariCli) => name switch
{
    "filesystem" => new FileSystemAdapter(sandbox, film?.Seed, film?.FrozenAt),
    "soro" => new SoroAdapter(sandbox, new CliSoroProbe(soroCli), film?.Seed, film?.FrozenAt),
    "lily" => new LilyAdapter(sandbox, new CliLilyProbe(lyscCli), film?.Seed, film?.FrozenAt),
    "kakiwari" => new KakiwariAdapter(sandbox, new CliKakiwariProbe(kakiwariCli), film?.Seed, film?.FrozenAt),
    "suonatore" => new SuonatoreAdapter(sandbox, new CliSuonatoreProbe(), film?.Seed, film?.FrozenAt),
    _ => throw new ArgumentException($"unknown adapter '{name}'"),
};

// drawtext needs a font that covers the caption language; the ffmpeg
// default often lacks CJK and renders tofu. Prefer a Noto CJK face.
static string? CaptionFont()
{
    foreach (var candidate in new[]
    {
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
        "/usr/share/fonts/opentype/noto/NotoSerifCJK-Regular.ttc",
        "/System/Library/Fonts/ヒラギノ角ゴシック W3.ttc",
        "C:/Windows/Fonts/YuGothM.ttc",
        "C:/Windows/Fonts/msgothic.ttc",
    })
        if (File.Exists(candidate)) return candidate;
    return null;
}

// For captions all in Latin letters, which look poor in a Japanese face.
static string? LatinFont() => new[] { "C:/Windows/Fonts/seguisb.ttf", "/System/Library/Fonts/HelveticaNeue.ttc",
    "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf" }.FirstOrDefault(File.Exists);

// The first line ffmpeg says of itself, or null when there is no ffmpeg.
static string? FfmpegVersion()
{
    try { return Processes.Run("ffmpeg", ["-version"], TimeSpan.FromSeconds(20)).Output.Split('\n')[0].Trim(); }
    catch (System.ComponentModel.Win32Exception) { return null; }
}

static bool RunFfmpeg(string arguments, out bool found)
{
    found = true;
    try
    {
        var psi = new ProcessStartInfo("ffmpeg", "-hide_banner -nostdin -loglevel error " + arguments)
        {
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi);
        if (proc is null) return false;
        var error = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0) Console.Error.WriteLine(error.Trim());
        return proc.ExitCode == 0;
    }
    catch (System.ComponentModel.Win32Exception) { found = false; return false; }
}

static int Record(string[] args)
{
    if (args.Length < 1) { Console.Error.WriteLine("usage: ripresa record <file> --out <dir> [--adapter <name>] [--code <path>] [--launch] [--extension <id, .vsix or folder>]... [--setting <name>=<value>]... [--all]"); return 2; }
    var file = args[0];
    string? outDir = null, codePath = "code";
    string adapterName = "filesystem", soroCli = "soro", lyscCli = "lysc", kakiwariCli = "kakiwari";
    var (launched, all) = (false, false);
    var extensions = new List<string>();
    // Settings of the editor that are this machine's own, as where a product keeps what it needs: not in a storyboard.
    var ownSettings = new List<(string Name, string Value)>();
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--out" && i + 1 < args.Length) outDir = args[++i];
        else if (args[i] == "--setting" && i + 1 < args.Length && args[i + 1].IndexOf('=') is > 0 and var cut)
        { ownSettings.Add((args[i + 1][..cut], args[i + 1][(cut + 1)..])); i++; launched = true; }
        else if (args[i] == "--launch") launched = true;
        else if (args[i] == "--all") all = true;
        else if (args[i] == "--extension" && i + 1 < args.Length) { extensions.Add(args[++i]); launched = true; }
        else if (args[i] == "--code" && i + 1 < args.Length) codePath = args[++i];
        else if (args[i] == "--adapter" && i + 1 < args.Length) adapterName = args[++i];
        else if (args[i] == "--soro-cli" && i + 1 < args.Length) soroCli = args[++i];
        else if (args[i] == "--lysc-cli" && i + 1 < args.Length) lyscCli = args[++i];
        else if (args[i] == "--kakiwari-cli" && i + 1 < args.Length) kakiwariCli = args[++i];
        else { Console.Error.WriteLine($"unknown option '{args[i]}'"); return 2; }
    }
    if (outDir is null) { Console.Error.WriteLine("record needs --out <dir>"); return 2; }
    var tree = Parser.Parse(File.ReadAllText(file));
    if (Check.Run(tree).Any(d => d.Severity == Severity.Error)) { Console.Error.WriteLine("check has errors; not recording."); return 1; }
    var board = Model.Build(tree);
    var storyboardDir = Path.GetDirectoryName(Path.GetFullPath(file))!;
    outDir = Path.GetFullPath(outDir);
    Directory.CreateDirectory(outDir);

    // The editor and the adapter both work on this copy, never on the original.
    var sandbox = Path.Combine(outDir, "sandbox");
    // What the product wrote in the last take is not there when this one begins.
    if (File.Exists(Path.Combine(outDir, "plan.json")) && Directory.Exists(sandbox))
        try { Directory.Delete(sandbox, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"files of an earlier recording are still in use: {ex.Message}");
            return 1;
        }
    Sandbox.CopyTree(storyboardDir, sandbox, outDir);
    var adapter = MakeAdapter(adapterName, sandbox, board.Film, soroCli, lyscCli, kakiwariCli);

    // Prepare the isolated profile and tell the shooter exactly what runs.
    var consoles = ConsoleStage.Names(board);
    var profileDir = Path.Combine(outDir, "profile");
    if (consoles.Count > 0) launched = true;
    // Every take begins with the same window: what the last one left (its layout, that
    // messages are off, which is switched and not set) would be seen in this one.
    if (launched && Directory.Exists(profileDir))
        try { Directory.Delete(profileDir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"the window of an earlier recording is still open, or its files are in use: {ex.Message}");
            return 1;
        }
    Directory.CreateDirectory(Path.Combine(profileDir, "user-data", "User"));
    const string settings = """
        {
          "workbench.colorTheme": "Default Dark Modern",
          "workbench.colorCustomizations": { "editor.inactiveSelectionBackground": "#264f78" },
          "editor.fontSize": 18, "editor.cursorBlinking": "solid", "editor.minimap.enabled": false, "window.zoomLevel": 0, "window.commandCenter": false,
          "workbench.startupEditor": "none", "workbench.tips.enabled": false, "workbench.activityBar.location": "hidden",
          "chat.disableAIFeatures": true, "extensions.ignoreRecommendations": true,
          "extensions.autoUpdate": false, "extensions.autoCheckUpdates": false,
          "window.menuStyle": "custom", "window.dialogStyle": "custom",
          "terminal.integrated.gpuAcceleration": "off", "terminal.integrated.fontSize": 17, "terminal.integrated.cursorBlinking": false,
          "terminal.integrated.confirmOnExit": "never", "terminal.integrated.shellIntegration.enabled": false,
          "files.hotExit": "off", "update.mode": "none", "telemetry.telemetryLevel": "off"
        }
        """;
    var editorSettings = settings;
    if (ownSettings.Count > 0)
    {
        var merged = System.Text.Json.Nodes.JsonNode.Parse(settings)!.AsObject();
        foreach (var (name, value) in ownSettings) merged[name] = value;
        editorSettings = merged.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
    File.WriteAllText(Path.Combine(profileDir, "user-data", "User", "settings.json"), editorSettings);
    if (!launched)
    {
        Console.WriteLine("isolated editor profile -> " + profileDir);
        Console.WriteLine("first time only, install the extensions there (Ripresa, and the product's own):");
        Console.WriteLine($"  \"{codePath}\" --extensions-dir \"{Path.Combine(profileDir, "extensions")}\" --install-extension <ripresa.vsix>");
        Console.WriteLine("launch: " + Recorder.LaunchCommand(codePath, profileDir, sandbox));
        Console.WriteLine("then in that window run the command: Ripresa: Record (replay plan, mark scenes), and pick " + Path.Combine(outDir, "plan.json"));
        Console.WriteLine("waiting for scene markers in " + Path.Combine(outDir, "markers") + " ...");
    }
    var env = new RecordEnvironment(
        OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsWindows() ? "windows" : "linux",
        "Default Dark Modern", null, null, null);
    // Everything that is seen but not written in the storyboard. The storyboard itself is
    // left out, or no change of it would leave a scene as it was.
    string Surroundings()
    {
        var storyboard = Path.GetFullPath(file);
        var soundtrack = AudioPlanner.Plan(board, null).Music is { } music // heard, not filmed
            ? Path.GetFullPath(Path.Combine(storyboardDir, music.File)) : null;
        return Takes.HashFolder(storyboardDir, f => string.Equals(f, storyboard, StringComparison.OrdinalIgnoreCase)
            || string.Equals(f, soundtrack, StringComparison.OrdinalIgnoreCase)
            || Path.GetRelativePath(storyboardDir, f).Split('\\', '/').Contains(Outputs.FolderName)
            || f.StartsWith(outDir! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }
    var (ok, message) = consoles.Count > 0 ? InConsoles() : launched ? Launched()
        : Recorder.Run(board, storyboardDir, outDir, new OsScreenshotter(), env,
            TimeSpan.FromMinutes(30), adapter, sandbox);

    // Console windows need no editor: they are opened, used and filmed from here.
    (bool, string) InConsoles()
    {
        try
        {
            using var stage = new ConsoleStage(sandbox, profileDir, consoles.Count);
            var replay = new ConsoleReplay(CapturePlanner.Compile(board), outDir!, stage);
            return Recorder.Run(board, storyboardDir, outDir!, stage, env, TimeSpan.FromMinutes(40), adapter, sandbox, stage,
                () => new Thread(replay.Run) { IsBackground = true }.Start(),
                string.Join("\n", ConsoleStage.Fingerprint, adapterName, Surroundings()), all, Console.WriteLine);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or PlatformNotSupportedException or IOException)
        { return (false, ex.Message); }
    }

    // The window opens once the plan it replays is written, and closes with the recording.
    (bool, string) Launched()
    {
        var film = new FilmedEditor(() => EditorWindow.Open(codePath, profileDir, sandbox, Path.Combine(outDir!, "plan.json"), extensions));
        try
        {
            var setting = string.Join("\n", "2", editorSettings, adapterName, EditorWindow.Fingerprint(codePath, extensions), Surroundings());
            return Recorder.Run(board, storyboardDir, outDir!, film, env,
                TimeSpan.FromMinutes(40), adapter, sandbox, film, film.Open, setting, all, Console.WriteLine);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or PlatformNotSupportedException or IOException)
        { return (false, ex.Message); }
        finally { film.Dispose(); }
    }
    Console.WriteLine(message);
    if (ok) Console.WriteLine($"next: ripresa render {file} --out <dir> --events {Path.Combine(outDir, "events.jsonl")} --frames {Path.Combine(outDir, "frames")}");
    return ok ? 0 : 1;
}

// The editor window, opened when the recorder says so.
sealed class FilmedEditor(Func<EditorWindow> open) : IScreenshotter, IClipCamera, IDisposable
{
    private EditorWindow? _window;
    public void Open() => _window = open();
    public string? Capture(string pngPath) => _window!.Capture(pngPath);
    public string? Start(string clipPath) => _window!.Start(clipPath);
    public string? Stop(DateTimeOffset from, double seconds, IReadOnlyList<Cut> cuts) => _window!.Stop(from, seconds, cuts);
    public (Place? Place, string? Problem) Find(Gesture sought) => _window!.Find(sought);
    public string? Use(Gesture gesture, Place place) => _window!.Use(gesture, place);
    public Place? Caret() => _window!.Caret();
    public void Dispose() => _window?.Dispose();
}

static class Preview
{
    public static string Render(Storyboard board, IReadOnlyList<Diagnostic> diags)
    {
        var total = Math.Max(1, board.Scenes.Sum(s => s.DurationSeconds ?? 0));
        var sb = new StringBuilder();
        sb.Append("<!doctype html><meta charset=utf-8><title>");
        sb.Append(E(board.Film?.Title ?? "Ripresa storyboard"));
        sb.Append("</title><style>body{font-family:system-ui;margin:2rem;background:#111;color:#eee}" +
                  ".bar{display:flex;height:3rem;border-radius:.5rem;overflow:hidden}" +
                  ".seg{background:#2b6cb0;border-right:2px solid #111;padding:.4rem;font-size:.8rem;overflow:hidden}" +
                  ".card{background:#1c1c1c;border-radius:.5rem;padding:1rem;margin:1rem 0}" +
                  ".claim{font-size:1.1rem}.cap{color:#9ae6b4}.diag{color:#feb2b2}</style>");
        sb.Append($"<h1>{E(board.Film?.Title ?? "(untitled)")}</h1>");
        if (board.Film?.Promise is { } promise) sb.Append($"<p><em>{E(promise)}</em></p>");
        sb.Append("<div class=bar>");
        foreach (var s in board.Scenes)
            sb.Append($"<div class=seg style=\"width:{(s.DurationSeconds ?? 0) / total * 100:F1}%\">" +
                      $"{E(s.Name)}<br>{s.DurationSeconds:0.#}s</div>");
        sb.Append("</div>");
        foreach (var s in board.Scenes)
        {
            sb.Append($"<div class=card><h2>{E(s.Name)} <small>{s.DurationSeconds:0.#}s</small></h2>");
            foreach (var c in s.Clauses)
                sb.Append(c.Keyword switch
                {
                    "claim" => $"<p class=claim>{E(c.FirstString ?? c.RestText)}</p>",
                    "caption" => $"<p class=cap>「{E(c.FirstString ?? "")}」</p>",
                    _ => $"<p><code>{E(c.Keyword)}</code> {E(c.RestText)}</p>",
                });
            sb.Append("</div>");
        }
        foreach (var d in diags)
            sb.Append($"<p class=diag>{d.Severity} {d.Code}: {E(d.Message)}</p>");
        return sb.ToString();
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
}