using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ripresa.Core;

// A place in the filmed window, as parts of its width and height.
public sealed record Place(double X, double Y, double W, double H);

// Finds what is written in a VS Code window by asking the window itself (its
// debugging port, open on this machine only and only while it is filmed), so a
// storyboard names what to look at and never a coordinate.
public sealed class WindowText(int port)
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static int FreePort()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try { return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    // surface: "preview" is what a product draws, "editor" the texts beside it, null both.
    // Waits a moment for something that is only just appearing.
    public (Place? Place, string? Problem) Find(string text, string? surface, TimeSpan patience)
    {
        var until = DateTime.UtcNow + patience;
        Place? before = null;
        while (true)
        {
            var found = Task.Run(() => All(text, surface)).GetAwaiter().GetResult();
            // Seen twice in the same place: what is drawn above it may still be moving it.
            if (found.Count == 1 && (found[0] == before || DateTime.UtcNow > until)) return (found[0], null);
            before = found.Count == 1 ? found[0] : null;
            if (found.Count != 1 && DateTime.UtcNow > until)
                return (null, found.Count == 0 ? $"\"{text}\" is not to be seen in the {surface ?? "window"}"
                    : $"\"{text}\" is to be seen {found.Count} times in the {surface ?? "window"}; point at a longer text"
                        + (surface is null ? ", or say in preview or in editor" : ""));
            Thread.Sleep(100);
        }
    }

    private async Task<List<Place>> All(string text, string? surface)
    {
        var targets = JsonNode.Parse(await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list"))!.AsArray();
        string Of(JsonNode? target, string name) => (string?)target?[name] ?? "";
        var page = targets.FirstOrDefault(t => Of(t, "type") == "page" && Of(t, "url").Contains("workbench"))
            ?? throw new InvalidOperationException("the window does not answer");
        var search = JsonSerializer.Serialize(text);
        var window = await Evaluate(Of(page, "webSocketDebuggerUrl"), $$"""
            (() => { {{Finder}}
              const shown = [...document.querySelectorAll('iframe.webview')].map(f => ({ src: f.src, r: f.getBoundingClientRect(), v: f.checkVisibility({ visibilityProperty: true }) }));
              return { w: innerWidth, h: innerHeight, found: find(document, {{search}}, innerWidth, innerHeight),
                views: shown.filter(s => s.v && s.r.width > 0).map(s => ({ src: s.src, x: s.r.x, y: s.r.y })) };
            })()
            """);
        double width = (double)window["w"]!, height = (double)window["h"]!;
        var places = new List<Place>();
        void Add(JsonNode? found, double dx, double dy)
        {
            foreach (var f in found!.AsArray())
                places.Add(new((dx + (double)f!["x"]!) / width, (dy + (double)f["y"]!) / height,
                    (double)f["w"]! / width, (double)f["h"]! / height));
        }
        if (surface != "preview") Add(window["found"], 0, 0);
        if (surface != "editor")
            foreach (var view in window["views"]!.AsArray())
            {
                // The page inside the webview has the id its frame was given.
                var id = System.Text.RegularExpressions.Regex.Match(Of(view, "src"), @"[?&]id=([^&]+)").Groups[1].Value;
                var target = id.Length == 0 ? null : targets.FirstOrDefault(t => Of(t, "url").Contains("id=" + id));
                if (target is null) continue;
                Add(await Evaluate(Of(target, "webSocketDebuggerUrl"), $$"""
                    (() => { {{Finder}}
                      const inner = document.querySelector('iframe#active-frame');
                      return inner?.contentDocument ? find(inner.contentDocument, {{search}}, innerWidth, innerHeight) : [];
                    })()
                    """), (double)view!["x"]!, (double)view["y"]!);
            }
        return places;
    }

    // The innermost things that say just this, else those whose text has it in it.
    // A name on a button or a tab stands for the whole button or tab.
    private const string Finder = """
        const find = (doc, text, width, height) => {
          const plain = s => (s || '').replace(/\s+/g, ' ').trim();
          const all = [...doc.querySelectorAll('body *')].filter(e => !['SCRIPT', 'STYLE', 'OPTION'].includes(e.tagName));
          const own = e => plain([...e.childNodes].filter(n => n.nodeType === 3).map(n => n.data).join(''));
          let hits = all.filter(e => own(e) === text || plain(e.textContent) === text);
          if (!hits.length) hits = all.filter(e => plain(e.textContent).includes(text));
          hits = hits.filter(e => !hits.some(o => o !== e && e.contains(o)));
          const things = new Set(hits.map(e => e.closest('button, a, [role=tab], [role=button]') || e));
          return [...things].filter(e => e.checkVisibility({ visibilityProperty: true, opacityProperty: true }))
            .map(e => e.getBoundingClientRect())
            .filter(r => r.width > 0 && r.height > 0 && r.left >= 0 && r.top >= 0 && r.left < width && r.top < height)
            .map(r => ({ x: r.x, y: r.y, w: Math.min(r.width, width - r.x), h: Math.min(r.height, height - r.y) }));
        };
        """;

    private static async Task<JsonNode> Evaluate(string address, string expression)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(address), limit.Token);
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = 1, method = "Runtime.evaluate", @params = new { expression, returnByValue = true },
        }), WebSocketMessageType.Text, true, limit.Token);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(buffer, limit.Token);
                message.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            var answer = JsonNode.Parse(Encoding.UTF8.GetString(message.ToArray()))!;
            if ((int?)answer["id"] != 1) continue;
            return answer["result"]?["result"]?["value"]
                ?? throw new InvalidOperationException("the window could not be searched: " + answer.ToJsonString());
        }
    }
}
