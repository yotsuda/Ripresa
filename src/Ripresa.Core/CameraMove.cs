using System.Globalization;

namespace Ripresa.Core;

// `camera` on what was really recorded: moves inside the window, one after the
// other, spread evenly over the scene.
//   camera push editor then push table   camera wide then push diagnostics
// `push` goes closer to a surface, `wide` and `pull` show the whole window,
// `follow` goes to where something is done (what is written, pointed at or clicked)
// and shows the whole window when nothing is, `hold` leaves the camera where it is.
// The first scene begins with the whole window, the next ones where the one before
// ended.
public static class CameraMove
{
    private const double Closer = 1.45, MoveSeconds = 1.0, First = 0.3;

    // From second At on: the zoom and the point it is centred on, as a part of the window.
    public sealed record Shot(double At, double Zoom, double X, double Y);

    // Something worth going to.
    private sealed record Look(double From, double To, Shot Shot, Place Place);

    public static IReadOnlyList<Shot> Shots(TimelineScene scene, Shot? before = null) => Shots(scene.Camera, scene.Seconds, before, LooksOf(scene));

    public static IReadOnlyList<Shot> Shots(string? camera, double seconds, Shot? before = null) => Shots(camera, seconds, before, []);

    private static IReadOnlyList<Shot> Shots(string? camera, double seconds, Shot? before, IReadOnlyList<Look> looks)
    {
        var shots = new List<Shot> { before is null ? new(0, 1, 0.5, 0.5) : before with { At = 0 } };
        void Go(double at, Shot to)
        {
            if ((to.Zoom, to.X, to.Y) != (shots[^1].Zoom, shots[^1].X, shots[^1].Y))
                shots.Add(to with { At = Math.Round(Math.Max(First, at), 3) });
        }
        var moves = (camera ?? "").Split(" then ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < moves.Length; i++)
        {
            var (start, end) = (i * seconds / moves.Length, (i + 1) * seconds / moves.Length);
            var words = moves[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var place = PlaceOf(words.ElementAtOrDefault(1));
            if (words[0] == "push") Go(start, Centred(Closer, place.X, place.Y));
            else if (words[0] is "wide" or "pull") Go(start, Whole);
            else if (words[0] == "follow") Follow(looks.Where(l => l.From >= start && l.From < end).ToList(), end, Go, () => shots[^1]);
        }
        return shots;
    }

    private static readonly Shot Whole = new(0, 1, 0.5, 0.5);

    // The camera is there when it happens. It stays while the next thing can be seen
    // from where it is, and goes back when nothing comes for a while.
    private static void Follow(IReadOnlyList<Look> looks, double end, Action<double, Shot> go, Func<Shot> now)
    {
        const double early = 0.7, rest = 0.5, soon = 2;
        for (var i = 0; i < looks.Count; i++)
        {
            var look = looks[i];
            if (!IsSeen(look, now())) go(look.From - early, look.Shot);
            var next = i + 1 < looks.Count ? looks[i + 1].From : double.MaxValue;
            if (next > look.To + soon && look.To + rest < end - 0.8) go(look.To + rest, Whole);
        }
    }

    // Seen well: as near as it should be, and not at the edge.
    private static bool IsSeen(Look look, Shot from)
    {
        var half = 0.45 / from.Zoom;
        return Math.Abs(from.Zoom - look.Shot.Zoom) < 0.25
            && look.Place.X >= from.X - half && look.Place.X + look.Place.W <= from.X + half
            && look.Place.Y >= from.Y - half && look.Place.Y + look.Place.H <= from.Y + half;
    }

    private static IReadOnlyList<Look> LooksOf(TimelineScene scene)
    {
        const double closest = 2;
        // As near as shows all of it, with room around it.
        Look At(double from, double to, Place p, double nearest = closest) => new(from, to,
            Centred(Math.Round(Math.Clamp(Math.Min(0.75 / Math.Max(p.W, 0.01), 0.6 / Math.Max(p.H, 0.01)), 1, nearest), 3), p.X + p.W / 2, p.Y + p.H / 2), p);
        return (scene.Hands ?? []).Select(h => At(h.From, h.To, h.Place))
            .Concat((scene.Marks ?? []).Select(m => At(m.From, m.To, m.Place)))
            // What a click brings up is right of it or below, and is looked at for a while.
            .Concat((scene.Clicks ?? []).Select(c => At(c.At, c.At + 4, new(c.X, c.Y, Math.Min(0.44, 1 - c.X), Math.Min(0.3, 1 - c.Y)), 1.7)))
            .OrderBy(l => l.From).ToList();
    }

    // Where the camera stops at the edge of the window, there it is centred.
    private static Shot Centred(double zoom, double x, double y) =>
        new(0, zoom, Math.Round(Math.Clamp(x, 0.5 / zoom, 1 - 0.5 / zoom), 4), Math.Round(Math.Clamp(y, 0.5 / zoom, 1 - 0.5 / zoom), 4));

    // The text is on the left and what the product makes of it on the right;
    // findings are at the top there.
    private static (double X, double Y) PlaceOf(string? surface) => surface switch
    {
        "editor" => (0.25, 0.36),
        "terminal" => (0.5, 0.8),
        "chart" or "preview" => (0.75, 0.6),
        "grid" or "table" or "diagnostics" => (0.75, 0.36),
        _ => (0.5, 0.5),
    };

    // The beginning of a zoompan filter; the caller adds its size.
    public static string Filter(TimelineScene scene, Shot? before = null)
    {
        var shots = Shots(scene, before);
        string Along(Func<Shot, double> value)
        {
            var sum = N(value(shots[0]));
            for (var i = 1; i < shots.Count; i++)
            {
                var part = $"clip((on/30-{N(shots[i].At)})/{N(MoveSeconds)},0,1)";
                sum += $"+({N(value(shots[i]) - value(shots[i - 1]))})*{part}*{part}*(3-2*{part})";
            }
            return sum;
        }
        return $"zoompan=z='{Along(s => s.Zoom)}':x='iw*({Along(s => s.X)})-iw/zoom/2':y='ih*({Along(s => s.Y)})-ih/zoom/2'";
    }

    private static string N(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
