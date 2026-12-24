using System.Net;
using System.Text;
using System.Text.Json;

namespace Ripresa.Core;

// Renderer: storyboard + capture event log -> timeline -> frames -> video.
// The frames here are storyboard cards (what each scene shows, its caption,
// and the evidence the shoot recorded), not product screenshots: real
// screenshots arrive from the external recorder that consumes the same
// event log, and drop into the same timeline slots. Encoding is delegated
// to ffmpeg when present; without it the renderer still emits the timeline,
// an animated HTML preview, and one SVG frame per scene.

public sealed record TimelineScene(
    string Name, double StartSeconds, double Seconds,
    string? Claim, string? Caption, string? Show, string? Camera,
    IReadOnlyList<string> Evidence, string? FrameFile = null,
    string? Typing = null, string? ClipFile = null, IReadOnlyList<ShownKey>? Keys = null,
    IReadOnlyList<Mark>? Marks = null, IReadOnlyList<Click>? Clicks = null,
    IReadOnlyList<Hand>? Hands = null, IReadOnlyList<string>? Words = null)
{
    // The title is drawn by Ripresa; no window shows it.
    public bool IsTitle => Show?.Split(' ')[0] == "title";
}

// A key the viewer is told of while it is pressed.
public sealed record ShownKey(string Label, double From, double To);

public sealed record Timeline(
    string Film, string? Title, string? Promise, double TotalSeconds,
    IReadOnlyList<TimelineScene> Scenes)
{
    public string ToJson() => JsonSerializer.Serialize(new
    {
        film = Film, title = Title, promise = Promise, totalSeconds = TotalSeconds,
        scenes = Scenes.Select(s => new
        {
            name = s.Name, startSeconds = s.StartSeconds, seconds = s.Seconds,
            claim = s.Claim, caption = s.Caption, show = s.Show, camera = s.Camera,
            frameFile = s.FrameFile, clipFile = s.ClipFile, typing = s.Typing,
            evidence = s.Evidence,
        }),
    }, new JsonSerializerOptions { WriteIndented = true });
}

public static class Renderer
{
    // framesDirectory is where the external recorder drops real screenshots,
    // one per scene: <scene>.png (or .jpg/.jpeg/.webp), optionally prefixed
    // with the scene index as NN-<scene>.png. A scene with a real frame uses
    // it; a scene without one falls back to the storyboard card, and the
    // timeline says which is which instead of pretending.
    public static Timeline Compile(Storyboard board, IReadOnlyList<CaptureEvent>? events = null,
        string? framesDirectory = null, string? format = null)
    {
        var scenes = new List<TimelineScene>();
        var clock = 0.0;
        foreach (var scene in board.Scenes.Where(s => format is null || s.InFormat(format)))
        {
            var seconds = scene.DurationSeconds ?? 0;
            var evidence = (events ?? [])
                .Where(e => e.Scene == scene.Name && e.Kind == "expect")
                .Select(e => $"{(e.Message.StartsWith("pending") ? "…" : e.Ok ? "✓" : "✗")} {e.Text} — {e.Message}")
                .ToList();
            string? frameFile = null;
            string? clipFile = null;
            // `show title` alone is Ripresa's own card, and `show words` is one always; what the
            // window showed then is the scene before.
            var words = scene.Find("show") is { } said && said.RestText.Split(' ')[0] == "words" ? said.Strings : null;
            var card = words is not null || scene.Find("show")?.RestText.Trim() == "title" && !scene.FindAll("do").Any();
            if (framesDirectory is not null && !card)
            {
                // A recorded clip wins over a still: it carries the real
                // cursor and timing.
                var media = MediaOf(framesDirectory, scene.Name, scenes.Count);
                clipFile = media.FirstOrDefault(IsClip);
                frameFile = media.FirstOrDefault(f => !IsClip(f));
            }
            scenes.Add(new TimelineScene(scene.Name, clock, seconds,
                scene.Find("claim")?.FirstString,
                scene.Find("caption")?.FirstString,
                scene.Find("show")?.RestText,
                scene.Find("camera")?.RestText,
                evidence, frameFile,
                // Motion is derived, not declared separately: a scene that
                // types or edits gets a typing reveal; a storyboard card gets
                // a cursor that travels to the shown surface and clicks.
                scene.FindAll("do")
                    .Where(c => c.RestText.StartsWith("type") || c.RestText.StartsWith("edit"))
                    .Select(c => c.FirstString).FirstOrDefault(s => s is not null),
                clipFile, clipFile is null ? null : KeysOf(scene, Path.Combine(framesDirectory!, scene.Name + ".times.json")),
                clipFile is null ? null : Kept<Mark>(Mark.FileOf(framesDirectory!, scene.Name)),
                clipFile is null ? null : Kept<Click>(Click.FileOf(framesDirectory!, scene.Name)),
                clipFile is null ? null : Kept<Hand>(Hand.FileOf(framesDirectory!, scene.Name)), words));
            clock += seconds;
        }
        return new Timeline(board.Film?.Name ?? "(unnamed)", board.Film?.Title,
            board.Film?.Promise, clock, scenes);
    }

    private static IReadOnlyList<T>? Kept<T>(string file) =>
        File.Exists(file) ? JsonSerializer.Deserialize<List<T>>(File.ReadAllText(file)) : null;

    // By the times the editor pressed them at, else the planned ones. A short gap between two shows
    // that the same key was pressed again. Keys that only belong to typing tell the viewer nothing.
    private static readonly string[] TypingKeys = ["enter", "escape", "tab", "backspace", "delete"];
    private static List<ShownKey> KeysOf(Scene scene, string timesFile)
    {
        var gestures = scene.FindAll("do").Select(Gesture.Of).OfType<Gesture>().ToList();
        var seconds = scene.DurationSeconds ?? 0;
        var beat = GestureTiming.Beat(gestures, seconds);
        var times = GestureTiming.Schedule(gestures, seconds);
        if (File.Exists(timesFile) && JsonSerializer.Deserialize<List<List<double>>>(File.ReadAllText(timesFile)) is { } real
            && real.Count == times.Count) times = real;
        return gestures.Zip(times)
            .Where(g => g.First.Action == "press" && !TypingKeys.Contains(g.First.Text.Trim().ToLowerInvariant()))
            .SelectMany(g => g.Second.Select(at => new ShownKey(g.First.KeyLabel, at, Math.Round(at + beat * 0.8, 3)))).ToList();
    }

    private static readonly string[] ClipExtensions = [".mp4", ".mov", ".webm"];
    private static readonly string[] StillExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    public static bool IsClip(string file) => ClipExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());

    // The recorded files of a scene, the preferred first: <scene>.<ext>, or
    // NN-<scene>.<ext> with the scene's index in the format (any, when not given).
    public static IReadOnlyList<string> MediaOf(string framesDirectory, string scene, int? index = null)
    {
        if (!Directory.Exists(framesDirectory)) return [];
        var prefixes = index is { } i ? [$"{i:D2}-"] : Enumerable.Range(0, 100).Select(n => $"{n:D2}-");
        return ClipExtensions.Concat(StillExtensions)
            .SelectMany(ext => prefixes.Prepend("").Select(p => Path.Combine(framesDirectory, p + scene + ext)))
            .Where(File.Exists).Select(Path.GetFullPath).ToList();
    }

    // One SVG card per scene, at the format's size: window chrome, a hint of
    // the shown surface (grid / preview / diagnostics / title), caption band,
    // evidence. Coordinates are given for 1280x720 and scaled, as in Encode.cs,
    // which draws the same card with ffmpeg.
    public static string FrameSvg(Timeline timeline, TimelineScene scene,
        int width = 1280, int height = 720)
    {
        int X(double x) => (int)Math.Round(x * width / 1280);
        int Y(double y) => (int)Math.Round(y * height / 720);
        var sb = new StringBuilder();
        void Box(double x, double y, double w, double h, string fill, int radius = 0, string more = "") =>
            sb.Append($"<rect x=\"{X(x)}\" y=\"{Y(y)}\" width=\"{X(w)}\" height=\"{Y(h)}\" rx=\"{radius}\" fill=\"{fill}\"{more}/>");
        void Text(string text, double maxSize, double maxWidth, string fill, double x, double centerY,
            bool centered = true, bool bold = false) =>
            sb.Append($"<text x=\"{X(x)}\" y=\"{Y(centerY)}\" dominant-baseline=\"central\" fill=\"{fill}\" " +
                $"font-size=\"{SceneEncoder.FitSize(text, maxSize, X(maxWidth))}\"" +
                (centered ? " text-anchor=\"middle\"" : "") + (bold ? " font-weight=\"bold\"" : "") +
                $">{E(text)}</text>");

        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" " +
                  $"viewBox=\"0 0 {width} {height}\" font-family=\"sans-serif\">");
        Box(0, 0, 1280, 720, "#101418");
        if (scene.Words is { } said)
        {
            foreach (var (text, i) in said.Select((text, i) => (text, i)))
                Text(text, 90, 1100, "#f2f5f8", 640, 360 + (i - (said.Count - 1) / 2.0) * 110, bold: true);
            return sb.Append("</svg>").ToString();
        }
        if (scene.IsTitle)
        {
            Text(timeline.Title ?? timeline.Film, 110, 1040, "#f2f5f8", 640, 280, bold: true);
            Text(scene.Claim ?? "", 44, 1040, "#9fb0c3", 640, 400);
            if (scene.Caption is { } words)
            {
                Box(0, 600, 1280, 120, "#0b0e11");
                Text(words, 40, 1200, "#f2f5f8", 640, 660, bold: true);
            }
            return sb.Append("</svg>").ToString();
        }
        // Window chrome.
        Box(90, 60, 1100, 500, "#1a2027", 14, " stroke=\"#2c3644\"");
        Box(90, 60, 1100, 44, "#232b35", 14);
        foreach (var (dot, fill) in new[] { (32, "#e5534b"), (62, "#d29922"), (92, "#3fb950") })
            sb.Append($"<circle cx=\"{X(90) + dot}\" cy=\"{Y(82)}\" r=\"8\" fill=\"{fill}\"/>");
        Text($"{timeline.Title ?? timeline.Film} — {scene.Name}", 20, 800, "#9fb0c3", 640, 82);

        var show = scene.Show ?? "";
        if (show.Contains("diagnostic"))
        {
            Box(150, 150, 980, 90, "#3a2326", 10, " stroke=\"#e5534b\"");
            Text($"⚠ {scene.Evidence.FirstOrDefault() ?? "diagnostic"}", 28, 920, "#ffb4ae", 180, 195, centered: false);
            for (var i = 0; i < 5; i++) Box(150, 270 + i * 52, 700 - i * 90, 22, "#2c3644", 6);
        }
        else
        {
            // Grid / preview: column headers and rows, one cell highlighted.
            for (var c = 0; c < 5; c++) Box(150 + c * 196, 140, 180, 34, "#2b6cb0", 6);
            for (var r = 0; r < 7; r++)
                for (var c = 0; c < 5; c++)
                    Box(150 + c * 196, 190 + r * 48, 180, 34, r == 3 && c == 2 ? "#3fb950" : "#242e3a", 6);
        }
        // Evidence lines from the shoot, under the surface.
        var y = 538;
        foreach (var line in scene.Evidence.Take(2))
        {
            Text(line, 22, 1000, "#9ae6b4", 150, y, centered: false);
            y += 30;
        }
        // Caption band.
        Box(0, 600, 1280, 120, "#0b0e11");
        if (scene.Caption is { } caption) Text(caption, 40, 1200, "#f2f5f8", 640, 660, bold: true);
        sb.Append("</svg>");
        return sb.ToString();
    }

    // Animated HTML preview: the loop playing in a browser, captions and
    // camera push included, no encoder needed.
    public static string PreviewHtml(Timeline timeline)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><meta charset=utf-8><title>");
        sb.Append(E(timeline.Title ?? timeline.Film));
        sb.Append("</title><style>body{margin:0;background:#0b0e11;color:#f2f5f8;" +
                  "font-family:system-ui;display:grid;place-items:center;height:100vh}" +
                  ".stage{position:relative;width:min(96vw,1280px);aspect-ratio:16/9;" +
                  "background:#101418;border-radius:14px;overflow:hidden}" +
                  ".scene{position:absolute;inset:0;display:grid;place-items:center;opacity:0}" +
                  ".scene.on{opacity:1;transition:opacity .4s}" +
                  ".bar{position:fixed;left:0;right:0;bottom:0;display:flex;gap:1rem;" +
                  "align-items:center;padding:.8rem 1.2rem;background:#0b0e11}" +
                  ".bar input{flex:1}" +
                  ".card{text-align:center;padding:2rem;animation:push var(--dur) ease both}" +
                  ".claim{font-size:2.2rem;font-weight:700}.cap{position:absolute;left:0;right:0;" +
                  "bottom:0;padding:1.2rem;background:#0b0e11;font-size:1.8rem;font-weight:700;" +
                  "text-align:center}.ev{color:#9ae6b4;margin-top:1rem}" +
                  "@keyframes show{0%{opacity:0}2%{opacity:1}var(--end){opacity:1}" +
                  "calc(var(--end) + 2%){opacity:0}100%{opacity:0}}" +
                  "@keyframes push{from{transform:scale(1)}to{transform:scale(1.06)}}</style>");
        sb.Append($"<div class=stage style=\"--total:{timeline.TotalSeconds:0.#}s\">");
        foreach (var s in timeline.Scenes)
        {
            var start = timeline.TotalSeconds > 0 ? s.StartSeconds / timeline.TotalSeconds * 100 : 0;
            var end = timeline.TotalSeconds > 0
                ? (s.StartSeconds + s.Seconds) / timeline.TotalSeconds * 100 : 100;
            sb.Append($"<div class=scene style=\"animation-delay:{s.StartSeconds:0.#}s;" +
                      $"--dur:{s.Seconds:0.#}s;--end:{end - start:F1}%\">" +
                      $"<div class=card><div class=claim>{E(s.Claim ?? s.Name)}</div>");
            foreach (var line in s.Evidence)
                sb.Append($"<div class=ev>{E(line)}</div>");
            sb.Append("</div>");
            if (s.Caption is { } caption)
                sb.Append($"<div class=cap>{E(caption)}</div>");
            sb.Append("</div>");
        }
        sb.Append("</div>");
        // Scrub bar: play/pause and a slider over the timeline. The clock
        // is plain JS so the preview works from a file, no server.
        sb.Append($$"""
            <div class=bar><button id=play>Pause</button>
            <input id=scrub type=range min=0 max={{timeline.TotalSeconds:0.#}} step=0.05 value=0>
            <span id=clock>0.0s</span></div>
            <script>
            const scenes=[...document.querySelectorAll('.scene')];
            const starts=[{{string.Join(",", timeline.Scenes.Select(s => s.StartSeconds.ToString("0.#")))}}];
            const total={{timeline.TotalSeconds:0.#}};
            let t=0, playing=true, last=performance.now();
            const scrub=document.getElementById('scrub'), clock=document.getElementById('clock');
            function show(){ scenes.forEach((el,i)=>el.classList.toggle('on',
              t>=starts[i] && (i===starts.length-1 || t<starts[i+1])));
              scrub.value=t; clock.textContent=t.toFixed(1)+'s'; }
            function tick(now){ if(playing){ t=(t+(now-last)/1000)%total; show(); }
              last=now; requestAnimationFrame(tick); }
            scrub.addEventListener('input',()=>{ t=parseFloat(scrub.value); show(); });
            document.getElementById('play').addEventListener('click',e=>{
              playing=!playing; e.target.textContent=playing?'Pause':'Play'; });
            show(); requestAnimationFrame(tick);
            </script>
            """);
        return sb.ToString();
    }

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
