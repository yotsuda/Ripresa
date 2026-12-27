using System.Globalization;
using System.Text;

namespace Ripresa.Core;

// The ffmpeg filter graphs of one format: every scene becomes one stream [v] of
// the format's size, by itself (Parts.cs puts them together). A scene is a recorded clip, a real screenshot,
// or a storyboard card. The card is drawn by ffmpeg itself (drawbox and
// drawtext), because many ffmpeg builds cannot read SVG.
//
// Coordinates are given for 1280x720 and scaled to the format's size.
public sealed class SceneEncoder(int width, int height, string textDirectory, string? fontFile, string? latinFontFile = null)
{
    // The ffmpeg input of a scene.
    public string Input(TimelineScene scene) =>
        (scene.ClipFile ?? scene.FrameFile) is { } file
            ? $"-i \"{file}\" "
            : $"-f lavfi -t {N(scene.Seconds)} -i color=c=0x101418:s={width}x{height}:r=30 ";

    // The filters that turn the scene's input into [v], and, when a scene of the
    // window follows, its last picture into [last].
    public string Filters(int index, Timeline timeline)
    {
        var scene = timeline.Scenes[index];
        if (IsFilmed(timeline, index)) return Filmed(index, timeline, scene, melting: false);
        if (scene.Words is { } words)
            return $"{Ground(scene.Seconds, null)}[0:v][g]overlay=format=rgb{Words(words, scene.Seconds)}{Out}[v]";
        if (scene.IsTitle)
            return $"{Ground(scene.Seconds, null)}[0:v][g]overlay=format=rgb{TitleCard(timeline, scene)}{Out}[v]";
        var fade = $",setsar=1,fps=30,format=yuv420p,fade=t=in:st=0:d=0.4," +
                   $"fade=t=out:st={N(Math.Max(0, scene.Seconds - 0.4))}:d=0.4";
        return $"[0:v]null{Card(timeline, scene)}{fade}{CaptionBand(scene)}{Typing(scene)}{Cursor(scene)}";
    }

    // The same with the last picture of the scene before, input 1, melting away over
    // it. Right for the first MeltFrames only: after them the two are the same.
    public string MeltingFilters(int index, Timeline timeline) =>
        Filmed(index, timeline, timeline.Scenes[index], melting: true);

    private const double Melt = 0.35;
    public static readonly int MeltFrames = (int)Math.Ceiling(Melt * 30);

    public static int Frames(TimelineScene scene) => Math.Max(1, (int)Math.Round(scene.Seconds * 30));

    // Whether a scene is of the window and follows one that is.
    public static bool GoesOn(Timeline timeline, int index) => IsFilmed(timeline, index) && IsFilmed(timeline, index - 1);

    private static bool IsFilmed(Timeline timeline, int i) =>
        i >= 0 && i < timeline.Scenes.Count && (timeline.Scenes[i].ClipFile ?? timeline.Scenes[i].FrameFile) is not null;

    // Everything ends in the one form every player knows.
    public const string Bt709 = "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p," +
        "setparams=range=tv:color_primaries=bt709:color_trc=bt709:colorspace=bt709";
    private const string Out = ",setsar=1," + Bt709;

    // What was really recorded: the window with round corners on a ground of its
    // own and the caption under it, so nothing of the product is covered. The
    // camera moves inside the window. No synthetic cursor.
    // Scenes of the window that follow each other are one picture: nothing fades but
    // what is different, for a moment, and the camera goes on from where it is.
    private string Filmed(int index, Timeline timeline, TimelineScene scene, bool melting)
    {
        var (goesOn, stays) = (GoesOn(timeline, index), GoesOn(timeline, index + 1));
        CameraMove.Shot? before = null;
        for (var i = index; i > 0 && IsFilmed(timeline, i - 1); i--)
            if (i == 1 || !IsFilmed(timeline, i - 2))
                for (var k = i - 1; k < index; k++)
                    before = CameraMove.Shots(timeline.Scenes[k], before)[^1];
        var (x, y, w, h) = Window;
        var frames = Frames(scene);
        var still = scene.ClipFile is null ? $"loop=loop={frames - 1}:size=1:start=0,setpts=N/30/TB," : "";
        const int r = 14;
        var radius = X(r);
        // The shadow comes and goes with the window.
        var ground = goesOn && stays ? Ground(scene.Seconds, Window)
            : Ground(scene.Seconds, null, "g0") + Ground(scene.Seconds, Window, "g1") + "[g1]format=rgba" +
              (goesOn ? "" : ",fade=t=in:st=0.1:d=0.4:alpha=1") +
              (stays ? "" : $",fade=t=out:st={N(Math.Max(0, scene.Seconds - 0.3))}:d=0.3:alpha=1") + "[g2];[g0][g2]overlay=format=rgb[g];";
        return ground +
            $"color=c=black:s={w}x{h}:r=30:d=0.1,format=gray,trim=end_frame=1,geq=lum='255*clip({radius}+0.5-hypot(" +
            $"max(max({radius}-X,X-(W-1-{radius})),0),max(max({radius}-Y,Y-(H-1-{radius})),0)),0,1)'," +
            $"loop=loop=-1:size=1,trim=duration={N(scene.Seconds)}[m];" +
            // The window's own frame is cut off. Twice the size: the camera moves by less than a pixel.
            $"[0:v]{still}crop=iw-6:ih-6:3:3,fps=30,tpad=stop_mode=clone:stop_duration={N(scene.Seconds)}," +
            $"trim=end_frame={frames},setpts=PTS-STARTPTS," +
            $"scale={w * 2}:{h * 2}:force_original_aspect_ratio=decrease,pad={w * 2}:{h * 2}:(ow-iw)/2:(oh-ih)/2:color=0x181818,setsar=1{Marks(scene, w * 2, h * 2)}{Pointer(scene, w * 2, h * 2)}," +
            $"{CameraMove.Filter(scene, before)}:d=1:s={w}x{h}:fps=30,format=rgba[p];" +
            $"[p][m]alphamerge" + (goesOn ? "" : ",fade=t=in:st=0:d=0.3:alpha=1") +
            (!stays ? $",fade=t=out:st={N(Math.Max(0, scene.Seconds - 0.3))}:d=0.3:alpha=1[w];"
                : melting ? "[w];" : $",split[w][z];[z]trim=start_frame={frames - 1}[last];") +
            (melting ? $"[1:v]format=rgba,loop=loop=-1:size=1,setpts=N/30/TB,trim=duration={N(Melt)},fade=t=out:st=0:d={N(Melt)}:alpha=1[y];" : "") +
            // The first one comes up from a little below.
            $"[g][w]overlay={x}:{(goesOn ? y.ToString() : $"'{y}+{Y(60)}*pow(1-min(t/0.6,1),3)'")}:format=rgb" +
            (melting ? $"[u];[u][y]overlay={x}:{y}:format=rgb:eof_action=pass" : "") +
            $"{Caption(scene)}{Keys(scene)}{Out}[v]";
    }

    // What is pointed at stays as it is inside a frame, and the rest of the window
    // is darkened. Drawn on the window's picture, so it goes with the camera.
    // Marks that are lit at the same time are lit together: each would darken the other.
    private static string Marks(TimelineScene scene, int w, int h)
    {
        var together = new List<List<Mark>>();
        foreach (var mark in scene.Marks ?? [])
            if (together.Count > 0 && mark.From < together[^1].Max(m => m.To)) together[^1].Add(mark);
            else together.Add([mark]);
        var all = new StringBuilder();
        foreach (var (marks, k) in together.Select((m, k) => (m, k)))
        {
            const int margin = 12, radius = 16, line = 7;
            // How far a pixel is from the inner edge of the nearest frame.
            var far = marks.Select(mark =>
            {
                var (cx, cy) = ((mark.Place.X + mark.Place.W / 2) * w, (mark.Place.Y + mark.Place.H / 2) * h);
                var (hw, hh) = (mark.Place.W * w / 2 + margin, mark.Place.H * h / 2 + margin);
                return $"hypot(max(abs(X-{N(cx)})-{N(hw - radius)},0),max(abs(Y-{N(cy)})-{N(hh - radius)},0))-{radius}";
            }).Aggregate((a, b) => $"min({a},{b})");
            var (from, to) = (marks.Min(m => m.From), marks.Max(m => m.To));
            string Lit(int value) => $"'if(lt({far},{line}),{value},0)'";
            all.Append($"[q{k}];color=c=black:s={w}x{h}:r=30:d=0.1,trim=end_frame=1,format=gbrap," +
                $"geq=r={Lit(255)}:g={Lit(196)}:b={Lit(45)}:a='if(lt({far},0),0,if(lt({far},{line}),255,115))'," +
                $"loop=loop=-1:size=1,trim=duration={N(scene.Seconds)}," +
                $"fade=t=in:st={N(from)}:d=0.25:alpha=1,fade=t=out:st={N(Math.Max(from, to - 0.25))}:d=0.25:alpha=1[k{k}];" +
                $"[q{k}][k{k}]overlay=format=auto:enable='between(t,{N(from)},{N(to)})'");
        }
        return all.ToString();
    }

    // The mouse: an arrow that goes to where the window was clicked and is there in
    // time, and a ring at the moment it is pressed. The recording has no pointer of
    // its own, for nobody's hand was on the mouse.
    private static string Pointer(TimelineScene scene, int w, int h)
    {
        if (scene.Clicks is not { Count: > 0 } clicks) return "";
        const int size = 124, ring = 200;
        const double unit = 5.2, ringSeconds = 0.45;
        string Along(Func<Click, double> place, double first)
        {
            var sum = N(first);
            for (var i = 0; i < clicks.Count; i++)
            {
                var part = $"clip((t-{N(clicks[i].At - 0.85)})/0.7,0,1)";
                sum += $"+({N(place(clicks[i]) - (i == 0 ? first : place(clicks[i - 1])))})*{part}*{part}*(3-2*{part})";
            }
            return sum;
        }
        // How far a pixel is from the arrow's edge, in its own units; its tip is at 0,0.
        var (x, y) = ($"(X/{N(unit)}-2)", $"(Y/{N(unit)}-2)");
        var head = $"max(max(-{x},({x}-{y})*0.707),({y}-16+0.391*{x})*0.931)";
        var (along, across) = ($"(({x}-5.25)*0.385+({y}-12)*0.923)", $"(({x}-5.25)*0.923-({y}-12)*0.385)");
        var far = $"min({head},max(abs({across})-1.4,max({along}-5.5,-{along}-3)))";
        var white = $"'255*clip(0.5-({far})*{N(unit)},0,1)'";
        var (from, to) = (Math.Max(0, clicks[0].At - 1), Math.Min(scene.Seconds, clicks[^1].At + 1.4));
        var all = new StringBuilder();
        foreach (var (click, k) in clicks.Select((c, k) => (c, k)))
        {
            var edge = $"abs(hypot(X-{ring / 2},Y-{ring / 2})-14-T*170)";
            all.Append($"[r{k}];color=c=black:s={ring}x{ring}:r=30:d={N(ringSeconds)},format=gbrap," +
                $"geq=r=255:g=196:b=45:a='255*clip(5.5-{edge},0,1)*(1-T/{N(ringSeconds)})',setpts=PTS+{N(click.At)}/TB[o{k}];" +
                $"[r{k}][o{k}]overlay=x={N(click.X * w - ring / 2)}:y={N(click.Y * h - ring / 2)}:format=auto:eof_action=pass" +
                $":enable='between(t,{N(click.At)},{N(click.At + ringSeconds)})'");
        }
        return all + $"[a];color=c=black:s={size}x{size}:r=30:d=0.1,trim=end_frame=1,format=gbrap," +
            $"geq=r={white}:g={white}:b={white}:a='255*clip(0.5+(1.1-({far}))*{N(unit)},0,1)'," +
            $"loop=loop=-1:size=1,trim=duration={N(scene.Seconds)}," +
            $"fade=t=in:st={N(from)}:d=0.2:alpha=1,fade=t=out:st={N(to - 0.25)}:d=0.25:alpha=1[n];" +
            $"[a][n]overlay=x='{Along(c => c.X * w, (clicks[0].X - 0.1) * w)}-{N(2 * unit)}'" +
            $":y='{Along(c => c.Y * h, (clicks[0].Y + 0.2) * h)}-{N(2 * unit)}':format=auto:enable='between(t,{N(from)},{N(to)})'";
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

    // [g]: the ground, with the shadow of the window that stands on it.
    private string Ground(double seconds, (int X, int Y, int W, int H)? window, string name = "g") =>
        // An end outside the picture would be put somewhere by chance, elsewhere in every scene.
        $"gradients=s={width}x{height}:c0=0x4a45c4:c1=0x1f2f7a:c2=0x0a1024:nb_colors=3:x0=0:y0=0:x1={width - 1}:y1={height - 1}:speed=0.00001:r=30:d=0.1," +
        "trim=end_frame=1" + (window is not { } w ? "" :
            $",drawbox=x={w.X - X(3)}:y={w.Y + Y(8)}:w={w.W + X(6)}:h={w.H + Y(6)}:color=black@0.6:t=fill,gblur=sigma={X(14)}") +
        $",loop=loop=-1:size=1,trim=duration={N(seconds)}[{name}];";

    private int X(double x) => (int)Math.Round(x * width / 1280);
    private int Y(double y) => (int)Math.Round(y * height / 720);

    private string Box(double x, double y, double w, double h, string color) =>
        $",drawbox=x={X(x)}:y={Y(y)}:w={X(w)}:h={Y(h)}:color={color}:t=fill";

    // Text goes through a file, so no character of it needs escaping. It is
    // made smaller when it would be wider than its place.
    private string Text(string text, double maxSize, double maxWidth, string color, string x, int centerY,
        string more = "", string rise = "")
    {
        // Named by what it says, so that the same filters mean the same picture.
        var file = Path.GetFullPath(Path.Combine(textDirectory, $"text-{Freshness.StoryboardHash(text)[..12]}.txt"));
        File.WriteAllText(file, text);
        var face = text.All(c => c < 0x250 || c is >= '\u2010' and <= '\u2026' or >= '←' and <= '↓') ? latinFontFile ?? fontFile : fontFile;
        var font = face is null ? "" : $":fontfile={FilterPath(face)}";
        return $",drawtext=textfile={FilterPath(file)}{font}:expansion=none" +
               $":fontsize={FitSize(text, maxSize, maxWidth)}:fontcolor={color}:x={x}:y='{centerY}-text_h/2{rise}'{more}";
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

    // Words large on the ground, each by itself, coming up as it appears.
    private string Words(IReadOnlyList<string> words, double seconds)
    {
        var each = seconds / words.Count;
        return string.Concat(words.Select((text, i) =>
        {
            var (from, to) = (N(i * each), N((i + 1) * each));
            return Text(text, X(104), X(1120), "white", "(w-text_w)/2", height / 2,
                $":alpha='clip(min((t-{from})/0.25,({to}-t)/0.2),0,1)':enable='between(t,{from},{to})'",
                $"+{Y(46)}*pow(1-clip((t-{from})/0.4,0,1),3)");
        }));
    }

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
    private string Cursor(TimelineScene scene)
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
        return $"{ring}[b];color=c=white:s=18x18:r=30:d={N(scene.Seconds)}[c];" +
               $"[b][c]overlay=x='{X(120)}+({X(tx)}-{X(120)})*{progress}'" +
               $":y='{Y(560)}+({Y(ty)}-{Y(560)})*{progress}':eof_action=pass{Out}[v]";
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
