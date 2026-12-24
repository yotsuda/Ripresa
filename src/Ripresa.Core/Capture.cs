using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ripresa.Core;

// Primary capture: a storyboard compiles to a capture plan (ordered steps with
// scene timing), adapters execute the plan, and every step lands in an event
// log. The log, not a screen recording, is the material the renderer cuts
// from; re-running the same plan after a product change shows which scene
// broke, by name.

public enum StepKind { Do, Show, Expect, Camera, Caption }

public sealed record CaptureStep(
    int Index, string Scene, double SceneStartSeconds, double SceneSeconds,
    StepKind Kind, string Action, string Text, IReadOnlyList<string> Strings,
    Gesture? Gesture = null, IReadOnlyList<double>? Beats = null);

public sealed record CapturePlan(string Film, IReadOnlyList<CaptureStep> Steps)
{
    public double TotalSeconds => Steps.Count == 0 ? 0
        : Steps.Max(s => s.SceneStartSeconds + s.SceneSeconds);

    // workspace: the sandbox the steps' paths are relative to, for an editor
    // that replays the plan. filming: the scenes to film, when it is not all of
    // them; what is done in the others is done quickly, without the camera.
    public string ToJson(string? workspace = null, IReadOnlyList<string>? filming = null) => JsonSerializer.Serialize(new
    {
        film = Film,
        totalSeconds = TotalSeconds,
        workspace,
        filming,
        steps = Steps.Select(s => new
        {
            index = s.Index, scene = s.Scene,
            sceneStartSeconds = s.SceneStartSeconds, sceneSeconds = s.SceneSeconds,
            kind = s.Kind.ToString().ToLowerInvariant(),
            action = s.Action, text = s.Text, strings = s.Strings,
            gesture = s.Gesture is not { } g ? null : new
            {
                action = g.Action, target = g.Target, text = g.Text, times = g.Times, beats = s.Beats,
            },
        }),
    }, new JsonSerializerOptions { WriteIndented = true });
}

public static class CapturePlanner
{
    // Only clauses that change or observe the product become steps; claim and
    // voice stay in the storyboard for check and the renderer.
    public static CapturePlan Compile(Storyboard board)
    {
        var steps = new List<CaptureStep>();
        var clock = 0.0;
        foreach (var scene in board.Scenes)
        {
            var seconds = scene.DurationSeconds ?? 0;
            var gestures = Gesture.In(scene);
            var beats = new Queue<IReadOnlyList<double>>(GestureTiming.Schedule(gestures, seconds));
            foreach (var clause in scene.Clauses)
            {
                var kind = clause.Keyword switch
                {
                    "do" => StepKind.Do,
                    "show" => StepKind.Show,
                    "expect" => StepKind.Expect,
                    "camera" => StepKind.Camera,
                    "caption" => StepKind.Caption,
                    _ => (StepKind?)null,
                };
                if (kind is null) continue;
                var strings = clause.Tokens
                    .Where(t => t.Kind == SyntaxKind.StringLiteral)
                    .Select(t => Clause.Unquote(t.TokenText!)).ToList();
                var action = kind == StepKind.Do
                    ? clause.Tokens.Skip(1).FirstOrDefault(t => t.Kind == SyntaxKind.Identifier)
                        ?.TokenText ?? ""
                    : clause.Keyword;
                if (action == "open") action = "vscode.open"; // the same action by its shorter name
                var gesture = kind == StepKind.Do ? Gesture.Of(clause) : null;
                steps.Add(new CaptureStep(steps.Count, scene.Name, clock, seconds,
                    kind.Value, action, clause.RestText, strings,
                    gesture, gesture is null ? null : beats.Dequeue()));
            }
            clock += seconds;
        }
        return new CapturePlan(board.Film?.Name ?? "(unnamed)", steps);
    }
}

public sealed record StepResult(bool Ok, string Message);

public interface ICaptureAdapter
{
    string Name { get; }
    // Execute one step. Returning not-Ok stops the shoot: a scene whose
    // expect failed must not be filmed as if the claim held.
    StepResult Execute(CaptureStep step);
    // Someone else (the editor being filmed) changed the files: what was
    // observed before no longer counts.
    void Changed() { }
}

public sealed record CaptureEvent(
    int Index, string Scene, double AtSeconds, string Kind, string Action,
    string Text, bool Ok, string Message);

public sealed record CaptureRun(IReadOnlyList<CaptureEvent> Events, bool Completed)
{
    public string ToJsonLines() => string.Join("\n", Events.Select(e =>
        JsonSerializer.Serialize(new
        {
            index = e.Index, scene = e.Scene, atSeconds = e.AtSeconds,
            kind = e.Kind, action = e.Action, text = e.Text,
            ok = e.Ok, message = e.Message,
        })));
}

public static class CaptureRunner
{
    // A shoot stops at the first step that is not Ok. keepGoing is for looking,
    // not filming: verify needs to know of every scene whether it still holds.
    public static CaptureRun Run(CapturePlan plan, ICaptureAdapter adapter, bool keepGoing = false)
    {
        var events = new List<CaptureEvent>();
        foreach (var step in plan.Steps)
        {
            StepResult result;
            try { result = adapter.Execute(step); }
            catch (Exception ex) { result = new StepResult(false, ex.Message); }
            events.Add(new CaptureEvent(step.Index, step.Scene, step.SceneStartSeconds,
                step.Kind.ToString().ToLowerInvariant(), step.Action, step.Text,
                result.Ok, result.Message));
            if (!result.Ok && !keepGoing) break;
        }
        return new CaptureRun(events, Completed: events.Count == plan.Steps.Count && events.All(e => e.Ok));
    }
}

// Dry run: validates the action vocabulary and that referenced files exist,
// mutates nothing, and marks expect steps pending instead of guessing.
public sealed class DryRunAdapter(string baseDirectory) : ICaptureAdapter
{
    public string Name => "dry-run";
    // Paths earlier steps would have created, so a later vscode.open of a
    // copied file is not reported missing.
    private readonly HashSet<string> _wouldCreate = new();
    public StepResult Execute(CaptureStep step) => step.Kind switch
    {
        StepKind.Expect => new(true, "pending: evaluated only in a real shoot"),
        StepKind.Do => CheckDo(step),
        _ => new(true, "recorded"),
    };

    private StepResult CheckDo(CaptureStep step)
    {
        if (!FileSystemAdapter.KnownActions.Contains(step.Action))
            return new(false, $"unknown action '{step.Action}'; no adapter can film it");
        foreach (var path in step.Strings.Where(FileSystemAdapter.LooksLikePath))
        {
            if (step.Action is "copy" or "replace" or "vscode.open" or "vscode.edit")
                Sandbox.Resolve(baseDirectory, path); // throws when it leads out: a real shoot refuses it too
            if (step.Action is "copy" or "replace" or "vscode.open" or "vscode.edit"
                && !_wouldCreate.Contains(path)
                && !File.Exists(Path.Combine(baseDirectory, path))
                && !Directory.Exists(Path.Combine(baseDirectory, path))
                && !(step.Action == "copy" && path == step.Strings[^1]))
                return new(false, $"referenced path does not exist: {path}");
        }
        if (step.Action == "copy" && step.Strings.Count >= 2)
            _wouldCreate.Add(step.Strings[1].EndsWith('/')
                ? step.Strings[1] + Path.GetFileName(step.Strings[0])
                : step.Strings[1]);
        return new(true, "would execute");
    }
}

// Real shoot against a sandbox copy of the demo workspace. File actions
// actually happen; vscode.* actions verify their target and record intent
// (driving a real VS Code window is the extension-side adapter's job, which
// consumes the same plan JSON). Expect steps are evaluated, never assumed:
// an expect this adapter cannot observe fails the shoot instead of passing.
public sealed class FileSystemAdapter(string sandboxDirectory,
    string? seed = null, string? frozenAt = null) : ICaptureAdapter
{
    public string Name => "filesystem";
    public static readonly IReadOnlySet<string> KnownActions = new HashSet<string>
    {
        "open", "select", "go", "type", "press", "point", "click", "right-click", "choose", "wait",
        "copy", "replace", "edit", "vscode.open", "vscode.edit", "vscode.command",
        "web.goto", "web.click", "web.type", "terminal.run", "terminal.open", "console.open",
    };

    private string? _lastOpened;
    private string? _lastOutput;                 // of the last terminal.run
    private (int Start, int Length)? _place;     // chosen by select or go, in _lastOpened
    private string Resolve(string path) => Sandbox.Resolve(sandboxDirectory, path);

    public static bool LooksLikePath(string s) =>
        s.Contains('/') || s.Contains('\\') || Regex.IsMatch(s, @"\.\w{1,8}$");

    public StepResult Execute(CaptureStep step) => step.Kind switch
    {
        StepKind.Do => Do(step),
        StepKind.Expect => Expect(step),
        _ => new(true, "recorded"),
    };

    private StepResult Do(CaptureStep step)
    {
        switch (step.Action)
        {
            case "copy" when step.Strings.Count >= 2:
            {
                var src = Resolve(step.Strings[0]);
                var dst = Resolve(step.Strings[1]);
                if (Directory.Exists(dst) || step.Strings[1].EndsWith('/'))
                    dst = Path.Combine(dst, Path.GetFileName(src));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, overwrite: true);
                return new(true, $"copied {step.Strings[0]} -> {step.Strings[1]}");
            }
            case "replace" when step.Strings.Count >= 2:
                File.Copy(Resolve(step.Strings[1]), Resolve(step.Strings[0]), overwrite: true);
                return new(true, $"replaced {step.Strings[0]} with {step.Strings[1]}");
            case "vscode.open" when step.Strings.Count >= 1:
            {
                var path = Resolve(step.Strings[0]);
                if (!File.Exists(path) && !Directory.Exists(path))
                    return new(false, $"cannot open, does not exist: {step.Strings[0]}");
                (_lastOpened, _place) = (path, null);
                return new(true, $"open {step.Strings[0]} (window driving: extension adapter)");
            }
            case "terminal.run" when step.Strings.Count >= 1:
            {
                var environment = new Dictionary<string, string>();
                if (seed is not null) environment["RIPRESA_SEED"] = seed;
                if (frozenAt is not null) environment["RIPRESA_FROZEN_AT"] = frozenAt;
                var run = Processes.RunShell(step.Strings[0], TimeSpan.FromSeconds(30), sandboxDirectory, environment);
                if (run.TimedOut) return new(false, "timed out after 30s");
                _lastOutput = run.Output + run.Error;
                var first = _lastOutput.Split('\n').FirstOrDefault(l => l.Trim().Length > 0) ?? "";
                return new(run.ExitCode == 0, $"exit {run.ExitCode}: {first.Trim()}");
            }
            case "select" or "go" or "type":
                return Hand(step.Gesture);
            case "press" or "point" or "click" or "right-click" or "choose" or "wait" or "terminal.open" or "console.open":
                return new(false, $"{step.Action} needs a real window: ripresa record");
            case "edit":
                // Cell edits belong to the product under film (e.g. Soro's grid);
                // the filesystem adapter cannot perform them honestly.
                return new(false, "edit needs the product adapter; not filmed");
            default:
                return KnownActions.Contains(step.Action)
                    ? new(false, $"'{step.Action}' needs its own adapter; not filmed")
                    : new(false, $"unknown action '{step.Action}'");
        }
    }

    // Without an editor the same gestures change the file itself.
    private StepResult Hand(Gesture? gesture)
    {
        if (gesture is null) return new(false, "not written in a form that can be done");
        if (gesture.Target is "to terminal" or "to console") return new(false, "that needs a real window: ripresa record");
        if (_lastOpened is null || !File.Exists(_lastOpened)) return new(false, "no file is open");
        var text = File.ReadAllText(_lastOpened);
        if (gesture.Action == "type")
        {
            if (_place is not { } place) return new(false, "no place is chosen: select or go first");
            File.WriteAllText(_lastOpened, text.Remove(place.Start, place.Length).Insert(place.Start, gesture.Text));
            _place = (place.Start + gesture.Text.Length, 0);
            return new(true, $"typed \"{gesture.Text}\"");
        }
        var at = text.IndexOf(gesture.Text, StringComparison.Ordinal);
        if (at < 0) return new(false, $"\"{gesture.Text}\" is not in the file");
        if (text.IndexOf(gesture.Text, at + 1, StringComparison.Ordinal) >= 0)
            return new(false, $"\"{gesture.Text}\" is in the file more than once");
        var lineStart = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        while (text[lineStart] is ' ' or '\t') lineStart++;
        var lineEnd = text.IndexOfAny(['\r', '\n'], at) is >= 0 and var end ? end : text.Length;
        _place = gesture.Target switch
        {
            "after" => (at + gesture.Text.Length, 0),
            "before" => (at, 0),
            "line" => (lineStart, lineEnd - lineStart),
            _ => (at, gesture.Text.Length),
        };
        return new(true, $"{gesture.Action} \"{gesture.Text}\"");
    }

    private StepResult Expect(CaptureStep step)
    {
        var text = step.Text;
        var rows = Regex.Match(text, @"^rows\s*([<>]=?)\s*(\d+)$");
        if (rows.Success)
        {
            if (_lastOpened is null || !File.Exists(_lastOpened))
                return new(false, "rows expect with nothing opened");
            var count = File.ReadLines(_lastOpened).LongCount();
            var (sign, want) = (rows.Groups[1].Value, long.Parse(rows.Groups[2].Value));
            var holds = sign switch { ">" => count > want, ">=" => count >= want, "<" => count < want, _ => count <= want };
            return new(holds, $"rows = {count}, expect {sign} {want}");
        }
        // Text on the terminal: what the last command printed.
        var visible = Regex.Match(text, "^text \"([^\"]*)\" visible$");
        if (visible.Success)
        {
            // Or in the open file, as the gestures left it.
            var (place, shown) = _lastOutput is not null ? ("terminal", _lastOutput)
                : _lastOpened is not null && File.Exists(_lastOpened) ? ("file", File.ReadAllText(_lastOpened)) : ("", null);
            if (shown is null) return new(false, "text expect, but no file is open and no terminal.run has printed anything");
            var line = shown.Split('\n').FirstOrDefault(l => l.Contains(visible.Groups[1].Value));
            return new(line is not null, line is not null
                ? $"{place} shows: {line.Trim()}" : $"the {place} does not show \"{visible.Groups[1].Value}\"");
        }
        if (text == "title visible")
            return new(true, "title card is rendered by Ripresa itself");
        // check passes / diagnostic contains / recalculated < total: these are
        // observations of the product under film. Without its adapter there is
        // nothing honest to report, so the shoot stops here.
        return new(false, $"expect '{text}' cannot be observed by the {Name} adapter");
    }
}

// Product adapter for Soro: wraps the filesystem adapter and observes the
// product through its own CLI, the way CI does. `soro check BOOK --brief`
// ends 0 when no check fails and 1 when one does, and its report carries
// the findings, so `expect check passes` and `expect diagnostic contains`
// are observed, not assumed. The probe is injectable so tests can fake Soro.
public interface ISoroProbe
{
    // Returns (exit code, combined report text) for `soro check <book> --brief`.
    (int ExitCode, string Report) Check(string bookPath);
}

public sealed class CliSoroProbe(string soroCommand = "soro") : ISoroProbe
{
    public (int, string) Check(string bookPath)
    {
        var run = Processes.Run(soroCommand, ["check", bookPath, "--brief"], TimeSpan.FromMinutes(2));
        return run.TimedOut ? (2, "soro check timed out") : (run.ExitCode, run.Output + run.Error);
    }
}

public sealed class SoroAdapter(string sandboxDirectory, ISoroProbe probe,
    string? seed = null, string? frozenAt = null) : ICaptureAdapter
{
    public string Name => "soro";
    private readonly FileSystemAdapter _files = new(sandboxDirectory, seed, frozenAt);
    private string? _book;
    private (int ExitCode, string Report)? _lastCheck;
    public void Changed() => _lastCheck = null;

    public StepResult Execute(CaptureStep step)
    {
        if (step.Kind == StepKind.Do && step.Action == "vscode.open"
            && step.Strings.FirstOrDefault()?.EndsWith(".soro") == true)
        {
            var result = _files.Execute(step);
            if (result.Ok)
            {
                _book = Path.GetFullPath(Path.Combine(sandboxDirectory, step.Strings[0]));
                _lastCheck = null;
            }
            return result;
        }
        if (step.Kind == StepKind.Expect) return Expect(step);
        var done = _files.Execute(step);
        // Anything that changes files invalidates the last observation.
        if (done.Ok && step.Kind == StepKind.Do) _lastCheck = null;
        return done;
    }

    private (int ExitCode, string Report) Observe()
    {
        if (_book is null)
            throw new InvalidOperationException("no .soro book has been opened in this shoot");
        return _lastCheck ??= probe.Check(_book);
    }

    private StepResult Expect(CaptureStep step)
    {
        var text = step.Text;
        if (text == "check passes")
        {
            var (exit, report) = Observe();
            var first = report.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
            return new(exit == 0, exit == 0
                ? $"soro check passed: {first}"
                : $"soro check ended {exit}: {first}");
        }
        var diagnostic = Regex.Match(text, "^diagnostic contains \"([^\"]*)\"$");
        if (diagnostic.Success)
        {
            var (exit, report) = Observe();
            var needle = diagnostic.Groups[1].Value;
            var hit = report.Split('\n').FirstOrDefault(l =>
                l.Contains(needle, StringComparison.OrdinalIgnoreCase))?.Trim();
            return new(hit is not null, hit is not null
                ? $"diagnostic observed: {hit}"
                : $"no diagnostic containing \"{needle}\" (soro check ended {exit})");
        }
        if (text == "recalculated < total")
            // Soro exposes no recalculated-cell count through CLI or MCP yet,
            // so this claim cannot be filmed honestly. It stops the shoot
            // until Soro reports the count (see README, next steps).
            return new(false,
                "recalculated count is not exposed by Soro CLI/MCP yet; not filmed");
        return _files.Execute(step);
    }
}

// Product adapter for Lily#: same shape as the Soro adapter. `lysc check`
// observes `expect check passes` / `diagnostic contains`; `lysc notes`
// (JSON, every note as played) observes `expect notes > N`, so a claim
// about how much music is on screen is counted, not assumed. Engraving
// is deterministic, so a scene frame can also come from `lysc png`
// instead of a screenshot.
public interface ILilyProbe
{
    (int ExitCode, string Report) Check(string scorePath);
    int NoteCount(string scorePath);
}

public sealed class CliLilyProbe(string lyscCommand = "lysc") : ILilyProbe
{
    public (int, string) Check(string scorePath) => Run("check", scorePath);

    public int NoteCount(string scorePath)
    {
        var (exit, json) = Run("notes", scorePath);
        if (exit != 0) return -1;
        // {"error":null,"notes":[[start, length, pitch, …], …]}
        try { using var played = JsonDocument.Parse(json); return played.RootElement.GetProperty("notes").GetArrayLength(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return -1; }
    }

    private (int, string) Run(string command, string scorePath)
    {
        var run = Processes.Run(lyscCommand, [command, scorePath], TimeSpan.FromMinutes(2));
        return run.TimedOut ? (2, "lysc timed out") : (run.ExitCode, run.Output + run.Error);
    }
}

public sealed class LilyAdapter(string sandboxDirectory, ILilyProbe probe,
    string? seed = null, string? frozenAt = null) : ICaptureAdapter
{
    public string Name => "lily";
    private readonly FileSystemAdapter _files = new(sandboxDirectory, seed, frozenAt);
    private string? _score;
    private (int ExitCode, string Report)? _lastCheck;
    public void Changed() => _lastCheck = null;

    public StepResult Execute(CaptureStep step)
    {
        if (step.Kind == StepKind.Do && step.Action == "vscode.open"
            && step.Strings.FirstOrDefault()?.EndsWith(".lys") == true)
        {
            var result = _files.Execute(step);
            if (result.Ok)
            {
                _score = Path.GetFullPath(Path.Combine(sandboxDirectory, step.Strings[0]));
                _lastCheck = null;
            }
            return result;
        }
        if (step.Kind == StepKind.Expect) return Expect(step);
        var done = _files.Execute(step);
        if (done.Ok && step.Kind == StepKind.Do) _lastCheck = null;
        return done;
    }

    private (int ExitCode, string Report) Observe()
    {
        if (_score is null)
            throw new InvalidOperationException("no .lys score has been opened in this shoot");
        return _lastCheck ??= probe.Check(_score);
    }

    private StepResult Expect(CaptureStep step)
    {
        var text = step.Text;
        if (text == "check passes")
        {
            var (exit, report) = Observe();
            var first = report.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
            return new(exit == 0, exit == 0
                ? $"lysc check passed: {first}"
                : $"lysc check ended {exit}: {first}");
        }
        var diagnostic = Regex.Match(text, "^diagnostic contains \"([^\"]*)\"$");
        if (diagnostic.Success)
        {
            var (exit, report) = Observe();
            var needle = diagnostic.Groups[1].Value;
            var hit = report.Split('\n').FirstOrDefault(l =>
                l.Contains(needle, StringComparison.OrdinalIgnoreCase))?.Trim();
            return new(hit is not null, hit is not null
                ? $"diagnostic observed: {hit}"
                : $"no diagnostic containing \"{needle}\" (lysc check ended {exit})");
        }
        var notes = Regex.Match(text, @"^notes > (\d+)$");
        if (notes.Success)
        {
            if (_score is null)
                return new(false, "no .lys score has been opened in this shoot");
            var count = probe.NoteCount(_score);
            var threshold = int.Parse(notes.Groups[1].Value);
            return new(count > threshold,
                $"notes = {count} (lysc notes), claim needs > {threshold}");
        }
        return _files.Execute(step);
    }
}

// Product adapter for Kakiwari (slide typesetter). The slide is already
// a 16:9 picture, so scenes point at slides and the frame can be the
// slide itself. Observation: every slide fits (`check passes`), an
// overflowing slide is named with line and amount (`diagnostic
// contains`), and the deck's slide count (`slides > N`, counted from
// the deck text). The probe command is configurable because Kakiwari's
// check surface is its MCP server / language server; the default CLI
// form is a placeholder to align with the real one.
public interface IKakiwariProbe
{
    (int ExitCode, string Report) Check(string deckPath);
    int SlideCount(string deckPath);
}

public sealed class CliKakiwariProbe(string kakiwariCommand = "kakiwari") : IKakiwariProbe
{
    public (int, string) Check(string deckPath)
    {
        var run = Processes.Run(kakiwariCommand, ["check", deckPath], TimeSpan.FromMinutes(2));
        return run.TimedOut ? (2, "kakiwari check timed out") : (run.ExitCode, run.Output + run.Error);
    }

    public int SlideCount(string deckPath) =>
        File.ReadLines(deckPath).Count(l => l.StartsWith("slide "));
}

public sealed class KakiwariAdapter(string sandboxDirectory, IKakiwariProbe probe,
    string? seed = null, string? frozenAt = null) : ICaptureAdapter
{
    public string Name => "kakiwari";
    private readonly FileSystemAdapter _files = new(sandboxDirectory, seed, frozenAt);
    private string? _deck;
    private (int ExitCode, string Report)? _lastCheck;
    public void Changed() => _lastCheck = null;

    public StepResult Execute(CaptureStep step)
    {
        if (step.Kind == StepKind.Do && step.Action == "vscode.open"
            && step.Strings.FirstOrDefault() is { } opened
            && !opened.EndsWith(".ripresa"))
        {
            var result = _files.Execute(step);
            if (result.Ok)
            {
                _deck = Path.GetFullPath(Path.Combine(sandboxDirectory, opened));
                _lastCheck = null;
            }
            return result;
        }
        if (step.Kind == StepKind.Expect) return Expect(step);
        var done = _files.Execute(step);
        if (done.Ok && step.Kind == StepKind.Do) _lastCheck = null;
        return done;
    }

    private (int ExitCode, string Report) Observe()
    {
        if (_deck is null)
            throw new InvalidOperationException("no deck has been opened in this shoot");
        return _lastCheck ??= probe.Check(_deck);
    }

    private StepResult Expect(CaptureStep step)
    {
        var text = step.Text;
        if (text == "check passes")
        {
            var (exit, report) = Observe();
            var first = report.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
            return new(exit == 0, exit == 0
                ? $"every slide fits: {first}"
                : $"kakiwari check ended {exit}: {first}");
        }
        var diagnostic = Regex.Match(text, "^diagnostic contains \"([^\"]*)\"$");
        if (diagnostic.Success)
        {
            var (exit, report) = Observe();
            var needle = diagnostic.Groups[1].Value;
            var hit = report.Split('\n').FirstOrDefault(l =>
                l.Contains(needle, StringComparison.OrdinalIgnoreCase))?.Trim();
            return new(hit is not null, hit is not null
                ? $"finding observed: {hit}"
                : $"no finding containing \"{needle}\" (kakiwari check ended {exit})");
        }
        var slides = Regex.Match(text, @"^slides > (\d+)$");
        if (slides.Success)
        {
            if (_deck is null)
                return new(false, "no deck has been opened in this shoot");
            var count = probe.SlideCount(_deck);
            var threshold = int.Parse(slides.Groups[1].Value);
            return new(count > threshold, $"slides = {count}, claim needs > {threshold}");
        }
        return _files.Execute(step);
    }
}

// Product adapter for Suonatore (Lily# scores through owned VST3
// instruments, Windows). A scene declares `play "score.lys"`; the
// adapter bounces it to WAV through the probe and observes the sound
// itself: `expect audio audible` (RMS above silence) and
// `expect audio changed` (this bounce differs from the previous one —
// "an edit is heard at once", observed as a difference in the audio).
// The bounce command is a placeholder: Suonatore needs an offline
// render entry point for this to run for real.
public interface ISuonatoreProbe
{
    // Bounce the score to a WAV file; returns its path or null + error.
    string? Bounce(string scorePath, string outWav, out string? error);
}

public sealed class CliSuonatoreProbe(string suonatoreCommand = "suonatore") : ISuonatoreProbe
{
    public string? Bounce(string scorePath, string outWav, out string? error)
    {
        try
        {
            var run = Processes.Run(suonatoreCommand, ["bounce", scorePath, outWav], TimeSpan.FromMinutes(5));
            error = run.TimedOut ? "bounce timed out"
                : run.ExitCode != 0 || !File.Exists(outWav)
                    ? $"bounce ended {run.ExitCode}: {(run.Output + run.Error).Trim()}" : null;
            return error is null ? outWav : null;
        }
        catch (Exception ex) { error = ex.Message; return null; }
    }
}

public static class WavAnalysis
{
    // RMS of 16-bit PCM samples, normalised to 0..1. Returns -1 when the
    // file is not a readable PCM WAV.
    public static double Rms(string wavPath)
    {
        var bytes = File.ReadAllBytes(wavPath);
        var dataAt = -1;
        for (var i = 0; i + 8 < bytes.Length; i++)
            if (bytes[i] == 'd' && bytes[i + 1] == 'a' && bytes[i + 2] == 't' && bytes[i + 3] == 'a')
            { dataAt = i + 8; break; }
        if (dataAt < 0) return -1;
        double sum = 0;
        var count = 0;
        for (var i = dataAt; i + 1 < bytes.Length; i += 2)
        {
            var sample = (short)(bytes[i] | (bytes[i + 1] << 8)) / 32768.0;
            sum += sample * sample;
            count++;
        }
        return count == 0 ? -1 : Math.Sqrt(sum / count);
    }
}

public sealed class SuonatoreAdapter(string sandboxDirectory, ISuonatoreProbe probe,
    string? seed = null, string? frozenAt = null) : ICaptureAdapter
{
    public string Name => "suonatore";
    private readonly FileSystemAdapter _files = new(sandboxDirectory, seed, frozenAt);
    private string? _lastBounce;
    private double _lastRms = -1;
    private int _bounceCount;

    public StepResult Execute(CaptureStep step)
    {
        if (step.Kind == StepKind.Expect) return Expect(step);
        return _files.Execute(step);
    }

    private StepResult Expect(CaptureStep step)
    {
        if (step.Text is "audio audible" or "audio changed")
        {
            var score = Directory.GetFiles(sandboxDirectory, "*.lys",
                SearchOption.AllDirectories).FirstOrDefault();
            if (score is null)
                return new(false, "no .lys score in the sandbox to play");
            var wav = Path.Combine(sandboxDirectory, $"bounce-{++_bounceCount}.wav");
            var bounced = probe.Bounce(score, wav, out var error);
            if (bounced is null)
                return new(false, $"cannot bounce the score: {error}");
            var rms = WavAnalysis.Rms(bounced);
            if (step.Text == "audio audible")
            {
                _lastBounce = bounced; _lastRms = rms;
                return new(rms > 0.001,
                    $"bounce RMS = {rms:0.000} ({(rms > 0.001 ? "audible" : "silent")})");
            }
            var changed = _lastBounce is not null
                && !File.ReadAllBytes(_lastBounce).SequenceEqual(File.ReadAllBytes(bounced));
            var message = _lastBounce is null
                ? "no previous bounce to compare with"
                : $"bounce {(changed ? "differs from" : "is identical to")} the previous one " +
                  $"(RMS {_lastRms:0.000} -> {rms:0.000})";
            _lastBounce = bounced; _lastRms = rms;
            return new(changed, message);
        }
        return _files.Execute(step);
    }
}
