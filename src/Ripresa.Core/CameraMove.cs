using System.Globalization;

namespace Ripresa.Core;

// `camera` on what was really recorded: moves inside the window, one after the
// other, spread evenly over the scene.
//   camera push editor then push table   camera wide then push diagnostics
// `push` goes closer to a surface, `wide` and `pull` show the whole window,
// anything else (hold, follow) leaves the camera where it is. The first scene
// begins with the whole window, the next ones where the one before ended.
public static class CameraMove
{
    private const double Closer = 1.45, MoveSeconds = 1.1, First = 0.3;

    // From second At on: the zoom and the point it is centred on, as a part of the window.
    public sealed record Shot(double At, double Zoom, double X, double Y);

    public static IReadOnlyList<Shot> Shots(string? camera, double seconds, Shot? before = null)
    {
        var shots = new List<Shot> { before is null ? new(0, 1, 0.5, 0.5) : before with { At = 0 } };
        var moves = (camera ?? "").Split(" then ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < moves.Length; i++)
        {
            var words = moves[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var (zoom, x, y) = words[0] switch
            {
                "push" => (Closer, PlaceOf(words.ElementAtOrDefault(1)).X, PlaceOf(words.ElementAtOrDefault(1)).Y),
                "wide" or "pull" => (1.0, 0.5, 0.5),
                _ => (shots[^1].Zoom, shots[^1].X, shots[^1].Y),
            };
            if ((zoom, x, y) != (shots[^1].Zoom, shots[^1].X, shots[^1].Y))
                shots.Add(new(Math.Round(Math.Max(First, i * seconds / moves.Length), 3), zoom, x, y));
        }
        return shots;
    }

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
    public static string Filter(string? camera, double seconds, Shot? before = null)
    {
        var shots = Shots(camera, seconds, before);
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
        // At the edge the camera stops; zoompan sees to it.
        return $"zoompan=z='{Along(s => s.Zoom)}':x='iw*({Along(s => s.X)})-iw/zoom/2':y='ih*({Along(s => s.Y)})-ih/zoom/2'";
    }

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
