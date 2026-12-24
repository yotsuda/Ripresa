using System.Globalization;
using System.Text.Json;

namespace Ripresa.Core;

// Replays a plan in console windows. It speaks to the recorder the way the VS Code
// extension does (extension.ts, and the marker files in Record.cs), so a scene is
// filmed, cut and kept the same way.
public sealed class ConsoleReplay(CapturePlan plan, string outDir, ConsoleStage stage)
{
    private readonly string _markers = Path.Combine(outDir, "markers");
    private readonly List<string> _events = [];
    private readonly List<double[]> _times = [];
    private readonly List<long[]> _cuts = [];
    private long? _began, _filmedFrom;           // of the scene being filmed; what is cut out moves its beginning

    public void Run()
    {
        string? failure = null;
        try { Replay(); }
        catch (Exception ex) { failure = ex.Message; }
        // The log first: the recorder ends as soon as it sees done or failed.
        File.WriteAllText(Path.Combine(outDir, "events.jsonl"), string.Join("\n", _events) + "\n");
        if (failure is null) Mark("done", "done"); else Mark("failed", failure);
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void Until(long ms)
    {
        if (ms - Now is > 0 and var left) Thread.Sleep((int)left);
    }

    private void Mark(string name, string text)
    {
        var file = Path.Combine(_markers, name);
        File.WriteAllText(file + ".tmp", text);
        File.Move(file + ".tmp", file, overwrite: true);
    }

    private void WaitFor(string marker, int seconds, string what)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (File.Exists(Path.Combine(_markers, marker))) return;
            Thread.Sleep(100);
        }
        throw new InvalidOperationException(what);
    }

    private StepResult AskRecorder(CaptureStep step, string at = "request")
    {
        Mark($"step-{step.Index}.request", at);
        WaitFor($"step-{step.Index}.result", 900, $"the recorder did not answer step {step.Index}");
        using var answer = JsonDocument.Parse(File.ReadAllText(Path.Combine(_markers, $"step-{step.Index}.result")));
        return new(answer.RootElement.GetProperty("ok").GetBoolean(), answer.RootElement.GetProperty("message").GetString() ?? "");
    }

    private void Replay()
    {
        using var written = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "plan.json")));
        var filming = written.RootElement.GetProperty("filming") is { ValueKind: JsonValueKind.Array } some
            ? some.EnumerateArray().Select(s => s.GetString()).ToHashSet() : null;
        // Scenes filmed before and still good are gone through quickly, for what they leave behind.
        bool Quick(string scene) => filming is not null && !filming.Contains(scene);
        var last = plan.Steps.Where(s => !Quick(s.Scene)).Select(s => s.Index).DefaultIfEmpty(-1).Max();
        CaptureStep? before = null;
        foreach (var step in plan.Steps.TakeWhile(s => s.Index <= last))
        {
            if (before is not null && before.Scene != step.Scene && !Quick(before.Scene)) Finish(before);
            before = step;
            StepResult result;
            try { result = Quick(step.Scene) ? Do(step, filmed: false) : Do(step, filmed: true); }
            catch (Exception ex) { result = new(false, ex.Message); }
            if (!Quick(step.Scene) || !result.Ok)
                _events.Add(JsonSerializer.Serialize(new
                {
                    index = step.Index, scene = step.Scene, atSeconds = step.SceneStartSeconds, kind = step.Kind.ToString().ToLowerInvariant(),
                    action = step.Action, text = step.Text, ok = result.Ok, message = result.Message,
                }));
            if (!result.Ok) throw new InvalidOperationException(result.Message);
        }
        if (before is not null) Finish(before);
    }

    private StepResult Do(CaptureStep step, bool filmed)
    {
        if (step.Kind is not (StepKind.Do or StepKind.Expect)) return new(true, "recorded");
        if (step.Action == "console.open") return new(true, stage.Open(step.Strings[0], step.Strings[1], step.Strings.Skip(2)));
        if (step.Action == "wait") return _began is null ? AskRecorder(step) : WaitAndCut(step);
        if (step.Action.StartsWith("vscode.", StringComparison.Ordinal) || step.Action == "terminal.open")
            return new(false, $"'{step.Action}' needs an editor, and this storyboard is filmed in consoles");
        if (step.Gesture is not { } gesture) return AskRecorder(step);
        if (gesture.InWindow && gesture.Action != "point") return new(false, $"nothing can be used with {gesture.Action} in a console");
        if (!filmed) return gesture.Action == "point" ? new(true, "done quickly") : Perform(step, gesture, null);
        // The camera starts with the first gesture: what comes before it only sets the scene.
        if (_began is null) Roll(step.Scene);
        if (gesture.Action != "point")
        {
            var times = new List<double>();
            _times.Add([]);
            var result = Perform(step, gesture, times);
            _times[^1] = [.. times];
            return result;
        }
        var (from, to) = (step.Beats![0], step.Beats[1]);
        var at = NotTooLate(from);
        _times.Add([at, at + to - from]);
        var pointed = AskRecorder(step, at.ToString(CultureInfo.InvariantCulture));
        if (pointed.Ok) Thread.Sleep((int)((to - from) * 1000));
        return pointed;
    }

    // Without times nobody is watching: it is done at once.
    private StepResult Perform(CaptureStep step, Gesture gesture, List<double>? times)
    {
        void InTime(int i) { if (times is not null) times.Add(NotTooLate(step.Beats![i])); }
        switch (gesture.Action)
        {
            case "go" when gesture.Target == "to console":
                InTime(0);
                stage.Choose(gesture.Text);
                return new(true, $"went to console \"{gesture.Text}\"");
            case "type":
                for (var i = 0; i < gesture.Text.Length; i++)
                {
                    InTime(i);
                    stage.Type(gesture.Text[i].ToString());
                    if (times is null) Thread.Sleep(10); // a program that is given all at once takes it for a paste
                }
                break;
            case "press":
                for (var i = 0; i < gesture.Times; i++)
                {
                    if (times is null) Thread.Sleep(300);
                    InTime(i);
                    stage.Press(gesture.Text);
                }
                break;
            default:
                return new(false, $"{gesture.Action} needs a file in an editor, and this storyboard is filmed in consoles");
        }
        return new(true, $"{gesture.Action} \"{gesture.Text}\"");
    }

    // A little late is recorded; a lot, and the scene ends too soon.
    private double NotTooLate(double beat)
    {
        Until(_began!.Value + (long)(beat * 1000));
        var at = (Now - _began.Value) / 1000.0;
        return at - beat > 2.5 ? throw new InvalidOperationException(FormattableString.Invariant(
            $"the console did not answer for {at - beat:0.0} s, so this take is no good; film it again")) : at;
    }

    // As in extension.ts: of the seconds a wait is seen, some are left for what is found to be drawn.
    private StepResult WaitAndCut(CaptureStep step)
    {
        const int first = 1500, last = 1000;
        var from = Now;
        var answer = AskRecorder(step, "rolling");
        var to = Now - last;
        if (!answer.Ok || to - from <= first + 100) return answer;
        _cuts.Add([from + first, to]);
        _began += to - from - first;
        return answer with { Message = answer.Message + FormattableString.Invariant($"; {(to - from - first) / 1000.0:0.0} s of it are cut out") };
    }

    private void Roll(string scene)
    {
        Mark(scene + ".roll", "roll");
        WaitFor(scene + ".rolling", 60, $"the camera did not start for scene '{scene}'");
        _began = _filmedFrom = Now + 200;
        _cuts.Clear();
        _times.Clear();
    }

    private void Finish(CaptureStep last)
    {
        if (_began is { } began)
        {
            Until(began + (long)(last.SceneSeconds * 1000) + 300);
            File.WriteAllText(Path.Combine(outDir, "frames", last.Scene + ".times.json"), JsonSerializer.Serialize(_times));
            if (_cuts.Count > 0) Mark(last.Scene + ".cuts", JsonSerializer.Serialize(_cuts));
        }
        else Thread.Sleep(500);                  // let the windows finish drawing
        Mark(last.Scene + ".ready", _filmedFrom?.ToString(CultureInfo.InvariantCulture) ?? "ready");
        _began = _filmedFrom = null;
        WaitFor(last.Scene + ".ack", 300, $"recorder did not ack scene '{last.Scene}'");
    }
}
