using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ripresa.Core;

// What a hand does in the editor while the camera runs:
//   select "text" | select line "text" | go after "text" | go before "text"
//   go to terminal "name" | go to console "name"
//   type "text"   | press "ctrl+shift+up" [4 times]
//   point at [column] "text" [in preview | in editor | in console "name"]
//   point at "text" to "text" [in preview | in editor]
//   click "text" [beside "text"] [in preview | in editor]
//   right-click "text" [beside "text"] [in preview | in editor]
//   choose "text" from "what the list shows" [in preview | in editor]
//   point, click and choose may end in `after 6s`: so long after the gesture before
// select and go choose the place; type and press act on the place chosen last
// in the same scene. point lights up what is written somewhere in the window, or
// the whole column of a table that has it for its name. click and choose use what
// the product itself draws.
public sealed record Gesture(string Action, string? Target, string Text, int Times, bool Column = false, string? Beside = null, string? From = null)
{
    // Seconds of waiting that are seen before it: `do wait for` stands between it and the gesture before.
    public double Pause { get; init; }
    // Of a scene's last one: what it brings about is waited for, and then read.
    public double After { get; init; }
    // The console window it is meant for, when it says one.
    public string? Console { get; init; }
    // Of a point: the text it reaches to. It begins at the first `Text` and ends at the next `To` after it, as one reads.
    public string? To { get; init; }

    public static List<Gesture> In(Scene scene)
    {
        var (all, waits) = (new List<Gesture>(), 0);
        foreach (var clause in scene.FindAll("do"))
            if (Of(clause) is { } gesture) { all.Add(gesture with { Pause = gesture.Pause + waits * Awaited.Seen }); waits = 0; }
            else if (all.Count > 0 && Awaited.Of(clause.RestText) is not null) waits++;
        if (waits > 0) all[^1] = all[^1] with { After = waits * Awaited.Seen + Awaited.Read };
        return all;
    }

    public static readonly IReadOnlySet<string> Actions =
        new HashSet<string> { "select", "go", "type", "press", "point", "click", "right-click", "choose" };

    private static readonly Regex Form = new(
        """^(?:(select)(?: (line))?|(go) (after|before|to terminal|to console)|(type)|(press)) ("(?:[^"\\]|\\.)*")(?: (\d+) times)?$""");

    private static readonly Regex Pointing = new(
        """^point at (?:(column) )?("(?:[^"\\]|\\.)*")(?: in (?:(preview|editor)|console ("(?:[^"\\]|\\.)*")))?$""");

    // From one text to another: what lies between them is lit up as one.
    private static readonly Regex Spanning = new(
        """^point at ("(?:[^"\\]|\\.)*") to ("(?:[^"\\]|\\.)*")(?: in (preview|editor))?$""");

    private const string Quoted = "\"((?:[^\"\\\\]|\\\\.)*)\"";
    private static readonly Regex Using = new($"^(?:(right-)?click {Quoted}(?: beside {Quoted})?|choose {Quoted} from {Quoted})(?: in (preview|editor))?$");

    // Done with what is seen in the window, not in the text of the file.
    public bool InWindow => Action is "point" or "click" or "right-click" or "choose";
    public bool ChoosesPlace => Action is "select" or "go";

    // The gesture of a `do` clause; null when it is another action, or not
    // written in one of the forms above.
    public static Gesture? Of(Clause clause)
    {
        var words = clause.RestText.Trim();
        // `after 6s`: what is seen and heard now is left alone for that long first.
        if (Later.Match(words) is not { Success: true } later) return Written(words);
        return Written(words[..later.Index]) is { InWindow: true } held
            && double.TryParse(later.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and <= 120
                ? held with { Pause = seconds } : null;
    }

    private static readonly Regex Later = new(@" after (\d+(?:\.\d+)?)s$");

    private static Gesture? Written(string words)
    {
        if (Spanning.Match(words) is { Success: true } s)
            return Clause.Unquote(s.Groups[1].Value) is { Length: > 0 } first && Clause.Unquote(s.Groups[2].Value) is { Length: > 0 } last
                ? new("point", s.Groups[3].Success ? s.Groups[3].Value : null, first, 1) { To = last } : null;
        if (Pointing.Match(words) is { Success: true } p)
            return Clause.Unquote(p.Groups[2].Value) is { Length: > 0 } thing
                ? new("point", p.Groups[3].Success ? p.Groups[3].Value : null, thing, 1, p.Groups[1].Success)
                    { Console = p.Groups[4].Success ? Clause.Unquote(p.Groups[4].Value) : null } : null;
        if (Using.Match(words) is { Success: true } u)
        {
            string? Said(int i) => u.Groups[i + 1].Success ? Clause.Unquote($"\"{u.Groups[i + 1].Value}\"") : null;
            var used = new Gesture(Said(1) is null ? "choose" : u.Groups[1].Value + "click", u.Groups[6].Success ? u.Groups[6].Value : null,
                Said(1) ?? Said(3)!, 1, Beside: Said(2), From: Said(4));
            return used.Text.Length == 0 || used.Beside == "" || used.From == "" ? null : used;
        }
        var m = Form.Match(words);
        if (!m.Success || (m.Groups[8].Success && !m.Groups[6].Success)) return null;
        string? Group(int i) => m.Groups[i].Success ? m.Groups[i].Value : null;
        var times = m.Groups[8].Success ? int.TryParse(m.Groups[8].Value, out var n) ? n : 0 : 1;
        var text = Clause.Unquote(m.Groups[7].Value);
        return times is < 1 or > 100 || text.Length == 0 ? null
            : new((Group(1) ?? Group(3) ?? Group(5) ?? Group(6))!, Group(2) ?? Group(4), text, times);
    }

    // How a key is shown to the viewer: "ctrl+shift+up" is "Ctrl + Shift + ↑".
    public string KeyLabel => string.Join(" + ", Text.Split('+').Select(key => key.Trim().ToLowerInvariant() switch
    {
        "up" => "↑", "down" => "↓", "left" => "←", "right" => "→",
        "pageup" => "Page Up", "pagedown" => "Page Down", "escape" => "Esc",
        { Length: > 0 } other => char.ToUpperInvariant(other[0]) + other[1..],
        _ => "+",
    }));
}

// `do wait for "text" [in preview | in editor | in console "name"]`: nothing goes on
// until the window shows it. `do wait for console "name"`: until a program of the film
// has opened a console window, which has that name from then on. Written before a scene's first gesture it is not in the film. After one, the
// film shows how the waiting begins and how it ends, and what is between is cut out.
public static class Awaited
{
    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(14);
    public static readonly TimeSpan LongestFilmed = TimeSpan.FromMinutes(2);
    public const double Read = 2.5;              // seconds left for what a scene ends with
    public const double Seen = 3;                // seconds of the film a wait takes at most (extension.ts too)

    public static Gesture? Of(string rest) =>
        Regex.Match(rest.Trim(), """^wait for (console )?("(?:[^"\\]|\\.)*")(?: in (?:(preview|editor)|console ("(?:[^"\\]|\\.)*")))?$""") is { Success: true } m
        && !(m.Groups[1].Success && (m.Groups[3].Success || m.Groups[4].Success))
        && Clause.Unquote(m.Groups[2].Value) is { Length: > 0 } text
            ? new("wait", m.Groups[1].Success ? "console" : m.Groups[3].Success ? m.Groups[3].Value : null, text, 1)
                { Console = m.Groups[4].Success ? Clause.Unquote(m.Groups[4].Value) : null } : null;
}

// When each gesture of a scene happens, in seconds from the scene's start. The
// editor acts by it and the renderer shows the keys by it, and every take of a
// scene is the same.
public static class GestureTiming
{
    private const double Lead = 0.8, Tail = 1.2, Longest = 0.9, Character = 0.15, Pointing = 2;

    // In beats: a press or choosing a place is one, a character typed is less, and
    // what is pointed at or used is looked at for longer.
    private static double Beats(Gesture g) =>
        g.Action switch { "type" => g.Text.Length * Character, "point" or "click" or "right-click" or "choose" => Pointing, _ => g.Times };

    public static double Beat(IReadOnlyList<Gesture> gestures, double sceneSeconds)
    {
        var beats = gestures.Sum(Beats);
        return beats <= 0 ? Longest : Math.Clamp((sceneSeconds - Lead - Tail - gestures.Sum(g => g.Pause + g.After)) / beats, 0.02, Longest);
    }

    // The times of a scene's gestures: the real ones when its take in
    // `framesDirectory` has them, else the planned ones.
    public static (IReadOnlyList<IReadOnlyList<double>> Times, bool Real) Of(Scene scene, string? framesDirectory)
    {
        var planned = Schedule(Gesture.In(scene), scene.DurationSeconds ?? 0);
        var file = framesDirectory is null ? null : Path.Combine(framesDirectory, scene.Name + ".times.json");
        return planned.Count > 0 && File.Exists(file)
            && JsonSerializer.Deserialize<List<List<double>>>(File.ReadAllText(file)) is { } real
            && real.Count == planned.Count && real.All(t => t.Count > 0) ? (real, true) : (planned, false);
    }

    // Of a point: when it begins and when it ends.
    public static IReadOnlyList<IReadOnlyList<double>> Schedule(IReadOnlyList<Gesture> gestures, double sceneSeconds)
    {
        var beat = Beat(gestures, sceneSeconds);
        var at = Lead;
        var all = new List<IReadOnlyList<double>>();
        foreach (var gesture in gestures)
        {
            at += gesture.Pause;
            var (count, step) = gesture.Action switch
            {
                "type" => (gesture.Text.Length, beat * Character),
                "point" => (2, beat * Pointing),
                _ => (gesture.Times, beat),
            };
            all.Add(Enumerable.Range(0, count).Select(i => Math.Round(at + i * step, 3)).ToList());
            at += beat * Beats(gesture);
        }
        return all;
    }
}
