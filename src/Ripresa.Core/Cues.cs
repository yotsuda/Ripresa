namespace Ripresa.Core;

// What happens when in the film, for the one who writes its music. Only the
// storyboard knows which moments matter: `cue "the chart is there"` is a moment,
// that of the gesture it is written before (the beginning of the scene when none
// comes earlier), as a voice line is.
public sealed record Cue(double Seconds, string Scene, string Text);

// So many beats at such a tempo, from one moment to the next.
public sealed record Span(double From, double To, int Beats, int Tempo, double Ends);

public static class Cues
{
    // How long the last chord rings before the film is over.
    public const double Ring = 3;

    // By the times of the take in `framesDirectory`, where there is one of the
    // scene; Taken says of which scenes there is.
    public static (IReadOnlyList<Cue> Cues, IReadOnlySet<string> Taken) Of(Storyboard board, string? format, string? framesDirectory)
    {
        var (cues, taken, start) = (new List<Cue>(), new HashSet<string>(), 0.0);
        foreach (var scene in board.Scenes.Where(s => format is null || s.InFormat(format)))
        {
            var (times, real) = GestureTiming.Of(scene, framesDirectory);
            if (real) taken.Add(scene.Name);
            var done = 0;                        // gestures written before this clause
            foreach (var clause in scene.Clauses)
            {
                if (clause.Keyword == "do" && Gesture.Of(clause) is not null) done++;
                if (clause.Keyword != "cue" || clause.FirstString is not { } text) continue;
                var at = done == 0 ? 0 : done < times.Count ? times[done][0] : times[^1][^1];
                cues.Add(new Cue(Math.Round(start + at, 2), scene.Name, text));
            }
            start += scene.DurationSeconds ?? 0;
        }
        return (cues, taken);
    }

    // Beats and a whole tempo for every stretch, so that a bar begins on each
    // moment: whole bars where the tempo stays near the wished one, else a half
    // bar more or less. Each stretch begins where the one before it really ends,
    // so what is rounded does not add up.
    public static IReadOnlyList<Span> Spans(IEnumerable<double> moments, double total, double tempo = 100, int beatsInBar = 4)
    {
        var (spans, from) = (new List<Span>(), 0.0);
        foreach (var to in moments.Append(total - Ring).Where(m => m > 0).Distinct().Order())
        {
            var length = to - from;
            if (length < 0.2) continue;          // the same moment, to the ear
            var half = beatsInBar % 2 == 0 ? beatsInBar / 2 : beatsInBar;
            var most = Math.Max(1, (int)Math.Ceiling(length * tempo * 2 / 60 / half));
            var beats = Enumerable.Range(1, most).Select(n => n * half)
                .MinBy(b => Math.Abs(b * 60 / length / tempo - 1) + (b % beatsInBar == 0 ? 0 : 0.03));
            var speed = Math.Max(1, (int)Math.Round(beats * 60 / length));
            var ends = from + beats * 60.0 / speed;
            spans.Add(new Span(from, to, beats, speed, ends));
            from = ends;
        }
        return spans;
    }

    public static string Report(Storyboard board, string? format, string? framesDirectory, double tempo = 100, int beatsInBar = 4)
    {
        var (cues, taken) = Of(board, format, framesDirectory);
        var scenes = board.Scenes.Where(s => format is null || s.InFormat(format)).ToList();
        var lines = new List<string>();
        void Say(FormattableString line) => lines.Add(FormattableString.Invariant(line));

        var (start, starts) = (0.0, new List<(double At, int Order, string What)>());
        foreach (var scene in scenes)
        {
            starts.Add((start, 0, $"scene {scene.Name}"));
            start += scene.DurationSeconds ?? 0;
        }
        var total = start;
        var untaken = cues.Select(c => c.Scene).Distinct().Where(s => !taken.Contains(s)
            && scenes.First(x => x.Name == s).FindAll("do").Any(d => Gesture.Of(d) is not null)).ToList();
        Say($"{total:0.##}s{(format is null ? "" : $", format {format}")}");
        if (untaken.Count > 0)
            Say($"planned times, not those of a take, in: {string.Join(", ", untaken)}");
        foreach (var (at, _, what) in starts
            .Concat(cues.Select(c => (c.Seconds, 1, $"  cue \"{c.Text}\"")))
            .Concat(AudioPlanner.Plan(board, format).Lines.Select(l => (l.StartSeconds, 2, $"  voice \"{l.Text}\"")))
            .OrderBy(e => e.Item1).ThenBy(e => e.Item2))
            Say($"{at,7:0.00}  {what}");

        if (cues.Count == 0)
        {
            Say($"No cue yet: write cue \"what is seen\" before the gesture it is seen with, or first in the scene.");
            return string.Join("\n", lines);
        }
        Say($"");
        Say($"Music with a bar beginning on each cue, near {tempo:0.##} beats a minute:");
        foreach (var span in Spans(cues.Select(c => c.Seconds), total, tempo, beatsInBar))
        {
            var (bars, rest) = Math.DivRem(span.Beats, beatsInBar);
            var much = string.Join(" and ", new[] { bars > 0 ? $"{bars} bar{(bars == 1 ? "" : "s")}" : null, rest > 0 ? $"{rest} beat{(rest == 1 ? "" : "s")}" : null }.OfType<string>());
            var next = cues.FirstOrDefault(c => Math.Abs(c.Seconds - span.To) < 0.005)?.Text ?? "the last chord, which rings out";
            Say($"{span.From,7:0.00}  {much} at {span.Tempo}, to {span.Ends:0.00}: {next}");
        }
        return string.Join("\n", lines);
    }
}
