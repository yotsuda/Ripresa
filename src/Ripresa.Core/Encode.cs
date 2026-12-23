using System.Globalization;
using System.Text;

namespace Ripresa.Core;

// The ffmpeg filter graph of one format: every scene becomes one stream
// [v<i>] of the format's size. A scene is a recorded clip, a real screenshot,
// or a storyboard card. The card is drawn by ffmpeg itself (drawbox and
// drawtext), because many ffmpeg builds cannot read SVG.
//
// Coordinates are given for 1280x720 and scaled to the format's size.
public sealed class SceneEncoder(int width, int height, string textDirectory, string? fontFile, string? latinFontFile = null)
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
        if (scene.ClipFile is not null || scene.FrameFile is not null) return Filmed(index, scene);
        if (scene.IsTitle)
            return $"{Ground(index, scene.Seconds, null)}[{index}:v][g{index}]overlay=format=rgb{TitleCard(timeline, scene)}{Out}[v{index}];";
        var fade = $",setsar=1,fps=30,format=yuv420p,fade=t=in:st=0:d=0.4," +
                   $"fade=t=out:st={N(Math.Max(0, scene.Seconds - 0.4))}:d=0.4";
        return $"[{index}:v]null{Card(timeline, scene)}{fade}{CaptionBand(scene)}{Typing(scene)}{Cursor(index, scene)}";
    }

    // Everything ends in the one form every player knows.
    public const string Bt709 = "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p," +
        "setparams=range=tv:color_primaries=bt709:color_trc=bt709:colorspace=bt709";
    private const string Out = ",setsar=1," + Bt709;

    // What was really recorded: the window with round corners on a ground of its
    // own and the caption under it, so nothing of the product is covered. The
    // camera moves inside the window. No synthetic cursor.
    private string Filmed(int index, TimelineScene scene)
    {
        var (x, y, w, h) = Window;
        var frames = Math.Max(1, (int)Math.Round(scene.Seconds * 30));
        var still = scene.ClipFile is null ? $"loop=loop={frames - 1}:size=1:start=0,setpts=N/30/TB," : "";
        const int r = 14;
        var radius = X(r);
        return Ground(index, scene.Seconds, Window) +
            $"color=c=black:s={w}x{h}:r=30:d=0.1,format=gray,trim=end_frame=1,geq=lum='255*clip({radius}+0.5-hypot(" +
            $"max(max({radius}-X,X-(W-1-{radius})),0),max(max({radius}-Y,Y-(H-1-{radius})),0)),0,1)'," +
            $"loop=loop=-1:size=1,trim=duration={N(scene.Seconds)}[m{index}];" +
            // The window's own frame is cut off. Twice the size: the camera moves by less than a pixel.
            $"[{index}:v]{still}crop=iw-6:ih-6:3:3,fps=30,tpad=stop_mode=clone:stop_duration={N(scene.Seconds)}," +
            $"trim=end_frame={frames},setpts=PTS-STARTPTS," +
            $"scale={w * 2}:{h * 2}:force_original_aspect_ratio=decrease,pad={w * 2}:{h * 2}:(ow-iw)/2:(oh-ih)/2:color=0x181818,setsar=1{Marks(index, scene, w * 2, h * 2)}," +
            $"{CameraMove.Filter(scene.Camera, scene.Seconds)}:d=1:s={w}x{h}:fps=30,format=rgba[p{index}];" +
            $"[p{index}][m{index}]alphamerge,fade=t=in:st=0:d=0.3:alpha=1,fade=t=out:st={N(Math.Max(0, scene.Seconds - 0.3))}:d=0.3:alpha=1[w{index}];" +
            $"[g{index}][w{index}]overlay={x}:{y}:format=rgb{Caption(scene)}{Keys(scene)}{Out}[v{index}];";
    }

    // What is pointed at stays as it is inside a frame, and the rest of the window
    // is darkened. Drawn on the window's picture, so it goes with the camera.
    private static string Marks(int index, TimelineScene scene, int w, int h)
    {
        var all = new StringBuilder();
        foreach (var (mark, k) in (scene.Marks ?? []).Select((m, k) => (m, k)))
        {
            const int margin = 12, radius = 16, line = 7;
            var (cx, cy) = ((mark.Place.X + mark.Place.W / 2) * w, (mark.Place.Y + mark.Place.H / 2) * h);
            var (hw, hh) = (mark.Place.W * w / 2 + margin, mark.Place.H * h / 2 + margin);
            // How far a pixel is from the frame's inner edge.
            var far = $"hypot(max(abs(X-{N(cx)})-{N(hw - radius)},0),max(abs(Y-{N(cy)})-{N(hh - radius)},0))-{radius}";
            string Lit(int value) => $"'if(lt({far},{line}),{value},0)'";
            all.Append($"[q{index}_{k}];color=c=black:s={w}x{h}:r=30:d=0.1,trim=end_frame=1,format=gbrap," +
                $"geq=r={Lit(255)}:g={Lit(196)}:b={Lit(45)}:a='if(lt({far},0),0,if(lt({far},{line}),255,115))'," +
                $"loop=loop=-1:size=1,trim=duration={N(scene.Seconds)}," +
                $"fade=t=in:st={N(mark.From)}:d=0.25:alpha=1,fade=t=out:st={N(Math.Max(mark.From, mark.To - 0.25))}:d=0.25:alpha=1[k{index}_{k}];" +
                $"[q{index}_{k}][k{index}_{k}]overlay=format=auto:enable='between(t,{N(mark.From)},{N(mark.To)})'");
        }
        return all.ToString();
    }

    // Where the recorded window stands: as large as it can be with the caption under it.
    private (int X, int Y, int W, int H) Window
    {
        get
        {
            var h = Math.Min(height * 0.84, width * 0.94 * 9 / 16);
            var w = h * 16 / 9;
            int Even(double v) => (int)(v / 2) * 2;
            return (Even((width - w) / 2), Even((height * 0.89 - h) / 2), Even(w), Even(h));
        }
    }

    // [g<index>]: the ground, with the shadow of the window that stands on it.
    private string Ground(int index, double seconds, (int X, int Y, int W, int H)? window) =>
        $"gradients=s={width}x{height}:c0=0x2a3f73:c1=0x0c1020:nb_colors=2:x0=0:y0=0:x1={width}:y1={height}:speed=0.00001:r=30:d=0.1," +
        "trim=end_frame=1" + (window is not { } w ? "" :
            $",drawbox=x={w.X - X(3)}:y={w.Y + Y(8)}:w={w.W + X(6)}:h={w.H + Y(6)}:color=black@0.6:t=fill,gblur=sigma={X(14)}") +
        $",loop=loop=-1:size=1,trim=duration={N(seconds)}[g{index}];";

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
        var face = text.All(c => c < 0x250 || c is >= '\u2010' and <= '\u2026' or >= '←' and <= '↓') ? latinFontFile ?? fontFile : fontFile;
        var font = face is null ? "" : $":fontfile={FilterPath(face)}";
        return $",drawtext=textfile={FilterPath(file)}{font}:expansion=none" +
               $":fontsize={FitSize(text, maxSize, maxWidth)}:fontcolor={color}:x={x}:y={centerY}-text_h/2{more}";
    }

    private string CaptionBand(TimelineScene scene) => scene.Caption is not { } caption ? ""
        : Box(0, 600, 1280, 120, "0x0b0e11@0.85") +
          Text(caption, 40, width * 0.94, "white", "(w-text_w)/2", Y(660));

    // Under the window, appearing with it.
    private string Caption(TimelineScene scene) => scene.Caption is not { } caption ? ""
        : Text(caption, X(38), width * 0.9, "white", "(w-text_w)/2",
            (Window.Y + Window.H + height) / 2, FadeText(scene.Seconds));

    private static string FadeText(double seconds) =>
        $":alpha='clip(min(t/0.3,({N(seconds)}-t)/0.3),0,1)'";

    // The keys pressed, in the window's lower right corner, each while it is pressed.
    private string Keys(TimelineScene scene) => string.Concat((scene.Keys ?? []).Select(key =>
        Text(key.Label, X(30), width * 0.5, "white", $"{Window.X + Window.W - X(40)}-text_w", Window.Y + Window.H - Y(48),
            $":box=1:boxcolor=0x2563eb@0.96:boxborderw={X(13)}:enable='between(t,{N(key.From)},{N(key.To)})'")));

    private string Typing(TimelineScene scene) => scene.Typing is not { } typing ? ""
        : Box(140, 470, 1000, 64, "black@0.85") +
          Text(typing, 34, X(940), "0x7ee787", X(170).ToString(), Y(502),
              $":alpha='min(t/{N(Math.Max(0.1, scene.Seconds * 0.7))},1)'");

    // The film's own card: its title and, under it, what the scene says.
    private string TitleCard(Timeline timeline, TimelineScene scene) =>
        Text(timeline.Title ?? timeline.Film, X(120), X(1040), "white", "(w-text_w)/2", Y(300), FadeText(scene.Seconds)) +
        ((scene.Claim ?? scene.Caption) is { Length: > 0 } claim
            ? Text(claim, X(38), X(1040), "0xb8c7e6", "(w-text_w)/2", Y(420), FadeText(scene.Seconds)) : "");

    // The storyboard card: the same picture as Renderer.FrameSvg.
    private string Card(Timeline timeline, TimelineScene scene)
    {
        var sb = new StringBuilder();
        sb.Append(Box(90, 60, 1100, 500, "0x1a2027")).Append(Box(90, 60, 1100, 44, "0x232b35"));
        sb.Append(Text($"{timeline.Title ?? timeline.Film} — {scene.Name}", 20, X(1000),
            "0x9fb0c3", "(w-text_w)/2", Y(82)));
        var show = scene.Show ?? "";
        if (show.Contains("diagnostic"))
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
               $":y='{Y(560)}+({Y(ty)}-{Y(560)})*{progress}':eof_action=pass{Out}[v{index}];";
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
