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
    public (Place? Place, string? Problem) Find(Gesture sought, TimeSpan patience)
    {
        var (text, surface, column) = (sought.Text, sought.Target, sought.Column);
        var until = DateTime.UtcNow + patience;
        Place? before = null;
        while (true)
        {
            var found = Task.Run(() => All(sought)).GetAwaiter().GetResult();
            if (sought.Action == "wait" && found.Count > 0) return (found[0], null); // however often it is there
            // Seen twice in the same place: what is drawn above it may still be moving it.
            if (found.Count == 1 && (found[0] == before || DateTime.UtcNow > until)) return (found[0], null);
            before = found.Count == 1 ? found[0] : null;
            if (found.Count != 1 && DateTime.UtcNow > until)
                return (null, found.Count == 0 ? $"{(column ? "a column " : "")}\"{text}\" is not to be seen in the {surface ?? "window"}"
                    : $"\"{text}\" is to be seen {found.Count} times in the {surface ?? "window"}; point at a longer text"
                        + (surface is null ? ", or say in preview or in editor" : ""));
            Thread.Sleep(100);
        }
    }

    // Uses what was found: presses the mouse on it, or takes a choice of a list. The
    // list a browser drops down is a window of its own that no camera here sees, so
    // the choice is made in the list itself, which tells the product as ever.
    public string? Use(Gesture gesture, Place place) => Task.Run(async () =>
    {
        if (gesture.Action == "choose") return (await All(gesture, act: true)).Count == 1 ? null : "the list is gone";
        var page = Page(JsonNode.Parse(await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list"))!.AsArray());
        var size = await Evaluate(page, "({ w: innerWidth, h: innerHeight })");
        var (x, y) = ((place.X + place.W / 2) * (double)size["w"]!, (place.Y + place.H / 2) * (double)size["h"]!);
        var (button, held) = gesture.Action == "right-click" ? ("right", 2) : ("left", 1);
        foreach (var (type, buttons) in new[] { ("mouseMoved", 0), ("mousePressed", held), ("mouseReleased", 0) })
            await Ask(page, "Input.dispatchMouseEvent", new { type, x, y, button = type == "mouseMoved" ? "none" : button, buttons, clickCount = type == "mouseMoved" ? 0 : 1 });
        return null;
    }).GetAwaiter().GetResult();

    public Place? Caret()
    {
        try
        {
            var found = Task.Run(async () => await Evaluate(Page(JsonNode.Parse(await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list"))!.AsArray()), """
                (() => {
                  const editors = [...document.querySelectorAll('.monaco-editor')].filter(e => e.checkVisibility());
                  const editor = editors.find(e => e.classList.contains('focused')) || editors[0];
                  const caret = editor?.querySelector('.cursors-layer .cursor')?.getBoundingClientRect();
                  if (!caret?.height) return { w: 0 };
                  const left = editor.querySelector('.view-lines').getBoundingClientRect().left;
                  return { x: left / innerWidth, y: caret.top / innerHeight, w: Math.max(caret.right - left, 1) / innerWidth, h: caret.height / innerHeight };
                })()
                """)).GetAwaiter().GetResult();
            return (double)found["w"]! == 0 ? null : new((double)found["x"]!, (double)found["y"]!, (double)found["w"]!, (double)found["h"]!);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or WebSocketException or OperationCanceledException) { return null; }
    }

    private static string Of(JsonNode? target, string name) => (string?)target?[name] ?? "";
    private static string Page(JsonArray targets) =>
        Of(targets.FirstOrDefault(t => Of(t, "type") == "page" && Of(t, "url").Contains("workbench"))
            ?? throw new InvalidOperationException("the window does not answer"), "webSocketDebuggerUrl");

    private async Task<List<Place>> All(Gesture sought, bool act = false)
    {
        var surface = sought.Target;
        var targets = JsonNode.Parse(await Http.GetStringAsync($"http://127.0.0.1:{port}/json/list"))!.AsArray();
        var search = JsonSerializer.Serialize(new { text = sought.Text, column = sought.Column, beside = sought.Beside, from = sought.From, to = sought.To, pointed = sought.Action == "point", act });
        var window = await Evaluate(Page(targets), $$"""
            (() => { {{Finder}}
              const shown = [...document.querySelectorAll('iframe.webview')].map(f => ({ src: f.src, r: f.getBoundingClientRect(), v: f.checkVisibility({ visibilityProperty: true }) }));
              return { w: innerWidth, h: innerHeight, found: {{(surface == "preview" ? "[]" : $"find(document, {search}, innerWidth, innerHeight)")}},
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
                      // Awaited, the page is touched as well: from then on it may play, and what it plays with is loaded.
                      if ({{(sought.Action == "wait" ? "true" : "false")}}) inner?.contentWindow?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Shift' }));
                      return inner?.contentDocument ? find(inner.contentDocument, {{search}}, innerWidth, innerHeight) : [];
                    })()
                    """, asUser: true), (double)view!["x"]!, (double)view["y"]!);
            }
        return places;
    }

    // The innermost things that say just this, else those whose text has it in it.
    // A name on a button or a tab stands for the whole button or tab. The name of a
    // column has cells right under it that begin and end where its own cell does: so
    // it is told from the same word elsewhere, whatever the table is made of.
    private const string Finder = """
        const find = (doc, { text, column, beside, from, to, pointed, act }, width, height) => {
          if (to) {
            // As one reads: line by line, and from the left in a line.
            const order = (a, b) => Math.abs(a.y - b.y) > Math.min(a.h, b.h) / 2 ? a.y - b.y : a.x - b.x;
            const first = find(doc, { text, pointed }, width, height).sort(order)[0];
            const last = first && find(doc, { text: to, pointed }, width, height).filter(r => order(r, first) >= 0).sort(order)[0];
            if (!last) return [];
            const x = Math.min(first.x, last.x), y = Math.min(first.y, last.y);
            return [{ x, y, w: Math.max(first.x + first.w, last.x + last.w) - x, h: Math.max(first.y + first.h, last.y + last.h) - y }];
          }
          const plain = s => (s || '').replace(/\s+/g, ' ').trim();
          // VS Code draws its menus in a root of their own.
          const within = root => [...root.querySelectorAll('*')].flatMap(e => e.shadowRoot ? [e, ...within(e.shadowRoot)] : [e]);
          const all = (doc.body ? within(doc.body) : []).filter(e => !['SCRIPT', 'STYLE', 'OPTION'].includes(e.tagName));
          if (from) {
            const lists = [...doc.querySelectorAll('select')].filter(s => s.checkVisibility() && plain(s.selectedOptions[0]?.textContent) === from
              && [...s.options].some(o => plain(o.textContent) === text));
            const at = lists.map(s => s.getBoundingClientRect()).map(r => ({ x: r.x, y: r.y, w: r.width, h: r.height }));
            if (act && lists.length === 1) {
              const list = lists[0];
              list.selectedIndex = [...list.options].findIndex(o => plain(o.textContent) === text);
              for (const type of ['input', 'change']) list.dispatchEvent(new Event(type, { bubbles: true }));
            }
            return at;
          }
          if (beside) {
            const [near] = [find(doc, { text: beside }, width, height)];
            if (near.length !== 1) return [];
            const far = r => Math.abs(r.y + r.h / 2 - near[0].y - near[0].h / 2) * 10 + Math.abs(r.x + r.w / 2 - near[0].x - near[0].w / 2);
            return find(doc, { text }, width, height).sort((a, b) => far(a) - far(b)).slice(0, 1);
          }
          const own = e => plain([...e.childNodes].filter(n => n.nodeType === 3).map(n => n.data).join(''));
          // What a closed panel keeps out of sight is not meant.
          const seen = says => all.filter(e => says(e) && e.checkVisibility({ visibilityProperty: true, opacityProperty: true }));
          let hits = seen(e => own(e) === text || plain(e.textContent) === text);
          // A button that shows a picture has its name for those who cannot see it.
          if (!hits.length) hits = seen(e => plain(e.getAttribute('aria-label')) === text);
          if (!hits.length) hits = seen(e => plain(e.textContent).includes(text));
          // Two buttons of one name: the one with the picture is told by what it says when the mouse rests on it.
          if (!hits.length) hits = seen(e => plain(e.getAttribute('title')).includes(text));
          hits = hits.filter(e => !hits.some(o => o !== e && e.contains(o)));
          if (column) return hits.map(hit => {
            for (let cell = hit; cell && cell !== doc.body; cell = cell.parentElement) {
              const r = cell.getBoundingClientRect(), x = r.x + r.width / 2;
              const under = y => {
                for (let e = doc.elementFromPoint(x, y); e; e = e.parentElement) {
                  const o = e.getBoundingClientRect();
                  if (Math.abs(o.x - r.x) < 1.5 && Math.abs(o.width - r.width) < 1.5) return !e.contains(cell);
                }
                return false;
              };
              let end = r.bottom;
              while (end + 3 < height && under(end + 3)) end += 3;
              if (r.width > 0 && r.y >= 0 && end > r.bottom) return { x: r.x, y: r.y, w: Math.min(r.width, width - r.x), h: end - r.y };
            }
          }).filter(Boolean);
          const things = new Set(hits.map(e => e.closest('button, a, [role=tab], [role=button]') || e));
          return [...things].filter(e => e.checkVisibility({ visibilityProperty: true, opacityProperty: true }))
            // What a pane cuts off is not seen: a frame goes around the part inside everything that holds it.
            // (Not for what is pressed: a menu lies outside what holds it.)
            .map(e => {
              const whole = e.getBoundingClientRect();
              if (!pointed) return whole;
              let { left, top, right, bottom } = whole;
              for (let p = e.parentElement; p; p = p.parentElement) {
                const style = doc.defaultView.getComputedStyle(p), o = p.getBoundingClientRect();
                if (style.overflowX !== 'visible') [left, right] = [Math.max(left, o.left), Math.min(right, o.right)];
                if (style.overflowY !== 'visible') [top, bottom] = [Math.max(top, o.top), Math.min(bottom, o.bottom)];
              }
              return right > left && bottom > top ? { x: left, y: top, left, top, width: right - left, height: bottom - top } : whole;
            })
            .filter(r => r.width > 0 && r.height > 0 && r.left >= 0 && r.top >= 0 && r.left < width && r.top < height)
            .map(r => ({ x: r.x, y: r.y, w: Math.min(r.width, width - r.x), h: Math.min(r.height, height - r.y) }));
        };
        """;

    // asUser: the page takes it for something its user did. A page plays no sound before
    // that, and a click sent from outside the window does not count.
    private static async Task<JsonNode> Evaluate(string address, string expression, bool asUser = false)
    {
        var answer = await Ask(address, "Runtime.evaluate", new { expression, returnByValue = true, userGesture = asUser });
        return answer["result"]?["result"]?["value"]
            ?? throw new InvalidOperationException("the window could not be searched: " + answer.ToJsonString());
    }

    private static async Task<JsonNode> Ask(string address, string method, object @params)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(address), limit.Token);
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = 1, method, @params,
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
            return answer["error"] is { } error ? throw new InvalidOperationException($"{method}: {error.ToJsonString()}") : answer;
        }
    }
}
