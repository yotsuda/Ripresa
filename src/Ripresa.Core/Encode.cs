using System.Globalization;
using System.Text;

namespace Ripresa.Core;

// The ffmpeg filter graph of one format: every scene becomes one stream
// [v<i>] of the format's size. A scene is a recorded clip, a real screenshot,
// or a storyboard card. The card is drawn by ffmpeg itself (drawbox and
// drawtext), because many ffmpeg builds cannot read SVG.
//
// Coordinates are given for 1280x720 and scaled to the format's size.
public sealed class SceneEncoder(int width, int height, string textDirectory, string? fontFile)
{
    private int _texts;

    // The ffmpeg input of a scene.
    public string Input(TimelineScene scene) =>
        (scene.ClipFile ?? scene.FrameFile) is { } file
            ? $"-i \"{file}\" "
            : $"-f lavfi -t {N(scene.Seconds)} -i color=c=0x101418:s={width}x{height}:r=30 ";

    // The filters that turn input <index> into [v<index>].
    public string Filters(int index, Timeline timeline, TimelineScene scene)
    {
        var fit = $"scale={width}:{height}:force_original_aspect_ratio=decrease," +
                  $"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:color=0x101418,";
        var fade = $",setsar=1,fps=30,format=yuv420p,fade=t=in:st=0:d=0.4," +
                   $"fade=t=out:st={N(Math.Max(0, scene.Seconds - 0.4))}:d=0.4";

        // A recorded clip has the real cursor in it: no synthetic one.
        if (scene.ClipFile is not null)
            return $"[{index}:v]{fit}fps=30,tpad=stop_mode=clone:stop_duration={N(scene.Seconds)}," +
                   $"trim=0:{N(scene.Seconds)},setpts=PTS-STARTPTS{fade}{CaptionBand(scene)}[v{index}];";

        if (scene.FrameFile is not null)
        {
            var frames = Math.Max(1, (int)Math.Round(scene.Seconds * 30));
            var move = scene.Camera?.Contains("push") == true
                ? $"zoompan=z='min(1+0.15*on/{frames},1.15)':x='iw/2-iw/zoom/2':y='ih/2-ih/zoom/2':d={frames}:s={width}x{height}:fps=30"
                : scene.Camera?.Contains("pull") == true
                ? $"zoompan=z='max(1.15-0.15*on/{frames},1)':x='iw/2-iw/zoom/2':y='ih/2-ih/zoom/2':d={frames}:s={width}x{height}:fps=30"
                : $"fps=30,loop=loop={frames - 1}:size=1:start=0,trim=end_frame={frames}";
            return $"[{index}:v]{fit}{move}{fade}{CaptionBand(scene)}{Typing(scene)}{Cursor(index, scene)}";
        }

        return $"[{index}:v]null{Card(timeline, scene)}{fade}{CaptionBand(scene)}{Typing(scene)}{Cursor(index, scene)}";
    }

    private int X(double x) => (int)Math.Round(x * width / 1280);
    private int Y(double y) => (int)Math.Round(y * height / 720);

    private string Box(double x, double y, double w, double h, string color) =>
        $",drawbox=x={X(x)}:y={Y(y)}:w={X(w)}:h={Y(h)}:color={color}:t=fill";

    // Text goes through a file, so no character of it needs escaping. It is
    // made smaller when it would be wider than its place.
    private string Text(string text, double maxSize, double maxWidth, string color, string x, int centerY,
        string more = "")
    {
        var file = Path.GetFullPath(Path.Combine(textDirectory, $"text-{_texts++:D2}.txt"));
        File.WriteAllText(file, text);
        var font = fontFile is null ? "" : $":fontfile={FilterPath(fontFile)}";
        return $",drawtext=textfile={FilterPath(file)}{font}:expansion=none" +
               $":fontsize={FitSize(text, maxSize, maxWidth)}:fontcolor={color}:x={x}:y={centerY}-text_h/2{more}";
    }

    private string CaptionBand(TimelineScene scene) => scene.Caption is not { } caption ? ""
        : Box(0, 600, 1280, 120, "0x0b0e11@0.85") +
          Text(caption, 40, width * 0.94, "white", "(w-text_w)/2", Y(660));

    private string Typing(TimelineScene scene) => scene.Typing is not { } typing ? ""
        : Box(140, 470, 1000, 64, "black@0.85") +
          Text(typing, 34, X(940), "0x7ee787", X(170).ToString(), Y(502),
              $":alpha='min(t/{N(Math.Max(0.1, scene.Seconds * 0.7))},1)'");

    // The storyboard card: the same picture as Renderer.FrameSvg.
    private string Card(Timeline timeline, TimelineScene scene)
    {
        var sb = new StringBuilder();
        sb.Append(Box(90, 60, 1100, 500, "0x1a2027")).Append(Box(90, 60, 1100, 44, "0x232b35"));
        sb.Append(Text($"{timeline.Title ?? timeline.Film} — {scene.Name}", 20, X(1000),
            "0x9fb0c3", "(w-text_w)/2", Y(82)));
        var show = scene.Show ?? "";
        if (show.Contains("title"))
        {
            if (scene.Claim is { Length: > 0 } claim)
                sb.Append(Text(claim, 72, X(1040), "0xf2f5f8", "(w-text_w)/2", Y(300)));
        }
        else if (show.Contains("diagnostic"))
        {
            sb.Append(Box(150, 150, 980, 90, "0x3a2326"));
            sb.Append(Text(scene.Evidence.FirstOrDefault() ?? "diagnostic", 28, X(920),
                "0xffb4ae", X(180).ToString(), Y(195)));
            for (var i = 0; i < 5; i++)
                sb.Append(Box(150, 270 + i * 52, 700 - i * 90, 22, "0x2c3644"));
        }
        else
        {
            for (var c = 0; c < 5; c++) sb.Append(Box(150 + c * 196, 140, 180, 34, "0x2b6cb0"));
            for (var r = 0; r < 7; r++)
                for (var c = 0; c < 5; c++)
                    sb.Append(Box(150 + c * 196, 190 + r * 48, 180, 34,
                        r == 3 && c == 2 ? "0x3fb950" : "0x242e3a"));
        }
        var y = 538;
        foreach (var line in scene.Evidence.Take(2))
        {
            sb.Append(Text(line, 22, X(1000), "0x9ae6b4", X(150).ToString(), Y(y)));
            y += 30;
        }
        return sb.ToString();
    }

    // A cursor that travels to the shown surface, then a ring that grows for
    // 0.4 s. drawbox cannot move with time (its `t` is the line's thickness),
    // so the cursor is an overlay and the ring is a few boxes, each shown in turn.
    private string Cursor(int index, TimelineScene scene)
    {
        var (tx, ty) = scene.Show switch
        {
            { } s when s.Contains("diagnostics") => (880, 300),
            { } s when s.Contains("preview") => (820, 360),
            { } s when s.Contains("title") => (640, 330),
            { } s when s.Contains("terminal") => (640, 520),
            _ => (640, 360),
        };
        var travel = Math.Max(0.1, scene.Seconds) * 0.4;
        var ring = new StringBuilder();
        for (var i = 0; i < 4; i++)
        {
            var half = 10 + i * 10;
            ring.Append($",drawbox=x={X(tx) + 9 - half}:y={Y(ty) + 9 - half}:w={half * 2}:h={half * 2}" +
                $":color=white@0.7:t=3:enable='between(t,{N(travel + i * 0.1)},{N(travel + i * 0.1 + 0.099)})'");
        }
        var progress = $"min(t/{N(travel)},1)";
        return $"{ring}[b{index}];color=c=white:s=18x18:r=30:d={N(scene.Seconds)}[c{index}];" +
               $"[b{index}][c{index}]overlay=x='{X(120)}+({X(tx)}-{X(120)})*{progress}'" +
               $":y='{Y(560)}+({Y(ty)}-{Y(560)})*{progress}':eof_action=pass,format=yuv420p[v{index}];";
    }

    // The font size at which the text is no wider than maxWidth. An estimate:
    // full-width characters are one em wide, the others a little over half.
    public static int FitSize(string text, double maxSize, double maxWidth)
    {
        var ems = text.Sum(c => c >= 0x2E80 ? 1.0 : 0.6);
        return (int)Math.Max(8, Math.Min(maxSize, ems > 0 ? maxWidth / ems : maxSize));
    }

    // A path as a filter option's value. ffmpeg reads it twice (the graph, then
    // the options), and ':' ends an option: the ':' of a Windows drive needs a
    // backslash that survives the first reading, which the quotes see to.
    public static string FilterPath(string path) =>
        "'" + path.Replace('\\', '/').Replace(":", "\\:").Replace("'", "'\\\\\\''") + "'";

    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
