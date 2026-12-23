import * as path from 'path';
import * as vscode from 'vscode';
import { randomBytes } from 'crypto';

// What the language server answers to ripresa/preview (StoryboardPreview.cs).
// The panel turns the files into addresses its page may load and hands the rest
// on as it is.
interface OutputFile { path: string; version: string; url?: string }
export interface PreviewMessage {
  title?: string;
  output?: string;
  formats: {
    name: string; declared: boolean;
    video?: { file: OutputFile; stale: boolean };
    shots: { frame?: OutputFile }[];
  }[];
  scenes: { line: number; lastLine: number }[];
}

export interface PreviewHost {
  /** The preview of a text; `file` is where it is saved, if it is. */
  ask(text: string, file: string | undefined): Promise<PreviewMessage>;
  /** Renders one format's video; resolves to what went wrong, or to undefined. */
  render(storyboard: string, output: string, format: string | undefined): Promise<string | undefined>;
}

/**
 * The preview: the storyboard played in the format chosen, scene by scene (the recorded screen, or the card where
 * there is none), or the video rendered from it; the scene's clauses and findings below. It shows the .ripresa
 * document edited last; the scene at the cursor is the scene shown, and a click goes to its line.
 */
export class Preview {
  private readonly panel: vscode.WebviewPanel;
  private readonly subscriptions: vscode.Disposable[] = [];
  private readonly roots: string[] = [];
  private timer: NodeJS.Timeout | undefined;
  private asked = 0;
  private latest: PreviewMessage | undefined;
  private rendering = false;

  constructor(private document: vscode.TextDocument, private readonly host: PreviewHost,
    onDispose: () => void) {
    this.addRootsOf(document);
    this.panel = vscode.window.createWebviewPanel('ripresa.preview', 'Ripresa',
      { viewColumn: vscode.ViewColumn.Beside, preserveFocus: true },
      { enableScripts: true, retainContextWhenHidden: true, localResourceRoots: this.rootUris() });
    // Recording and rendering write here, from this window or from a terminal.
    const outputs = vscode.workspace.createFileSystemWatcher(
      '**/ripresa-out/**/{*.png,*.jpg,*.jpeg,*.webp,*.render.json,events.jsonl}');
    this.subscriptions.push(outputs,
      outputs.onDidCreate(() => this.refreshSoon()),
      outputs.onDidChange(() => this.refreshSoon()),
      outputs.onDidDelete(() => this.refreshSoon()),
      this.panel.onDidChangeViewState(e => { if (e.webviewPanel.visible) { this.refreshSoon(); } }),
      this.panel.webview.onDidReceiveMessage((m: { type: string; line?: number; format?: string }) => {
        if (m.type === 'ready') { void this.refresh(); }
        else if (m.type === 'reveal' && m.line !== undefined) { void this.reveal(m.line); }
        else if (m.type === 'render' && m.format !== undefined) { void this.render(m.format); }
      }),
      vscode.workspace.onDidChangeTextDocument(e => {
        if (e.document === this.document) { this.refreshSoon(); }
      }),
      vscode.window.onDidChangeActiveTextEditor(editor => {
        if (editor?.document.languageId === 'ripresa') { this.show(editor.document); }
      }),
      vscode.window.onDidChangeTextEditorSelection(e => {
        if (e.textEditor.document === this.document) { this.follow(e.selections[0].active.line); }
      }));
    this.panel.onDidDispose(() => {
      clearTimeout(this.timer);
      this.asked++; // an answer on its way finds no page
      this.subscriptions.forEach(s => s.dispose());
      onDispose();
    });
    this.panel.webview.html = page(randomBytes(16).toString('hex'), this.panel.webview.cspSource);
  }

  show(document: vscode.TextDocument): void {
    this.panel.reveal(undefined, true);
    if (document === this.document) { return; }
    this.document = document;
    this.latest = undefined;
    this.addRootsOf(document);
    this.panel.webview.options = { enableScripts: true, localResourceRoots: this.rootUris() };
    void this.refresh();
  }

  private refreshSoon(): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.refresh(), 150);
  }

  private async refresh(showVideo = false): Promise<void> {
    const document = this.document;
    const asked = ++this.asked;
    this.panel.title = `Preview ${document.uri.path.split('/').pop() ?? ''}`;
    try {
      const message = await this.host.ask(document.getText(),
        document.uri.scheme === 'file' ? document.uri.fsPath : undefined);
      if (asked !== this.asked) { return; } // a later text was asked for meanwhile
      this.latest = message;
      this.address(message);
      const line = vscode.window.visibleTextEditors
        .find(e => e.document === document)?.selection.active.line;
      void this.panel.webview.postMessage(
        { type: 'preview', uri: document.uri.toString(), message, line, showVideo, rendering: this.rendering });
    } catch (err) {
      if (asked !== this.asked) { return; }
      this.say(err instanceof Error ? err.message : String(err));
    }
  }

  // ---- the output files ----

  private rootUris(): vscode.Uri[] { return this.roots.map(root => vscode.Uri.file(root)); }

  private addRootsOf(document: vscode.TextDocument): void {
    if (document.uri.scheme !== 'file') { return; }
    this.addRoot(vscode.workspace.getWorkspaceFolder(document.uri)?.uri.fsPath ?? path.dirname(document.uri.fsPath));
  }

  /** Whether it was new: a page may load files only from under its roots. */
  private addRoot(folder: string): boolean {
    const under = (root: string): boolean => {
      const relative = path.relative(root, folder);
      return !relative.startsWith('..') && !path.isAbsolute(relative);
    };
    if (this.roots.some(under)) { return false; }
    this.roots.push(folder);
    return true;
  }

  private address(message: PreviewMessage): void {
    // An output folder above the workspace.
    if (message.output && this.addRoot(message.output)) {
      this.panel.webview.options = { enableScripts: true, localResourceRoots: this.rootUris() };
    }
    const give = (file: OutputFile | null | undefined): void => {
      if (!file) { return; }
      file.url = this.panel.webview.asWebviewUri(vscode.Uri.file(file.path))
        .with({ query: `v=${file.version}` }).toString();
    };
    for (const format of message.formats) {
      give(format.video?.file);
      format.shots.forEach(shot => give(shot.frame));
    }
  }

  private async render(name: string): Promise<void> {
    if (this.rendering) { return; }
    const document = this.document;
    if (document.uri.scheme !== 'file') { this.say('Save the storyboard first: the video is made from the file.'); return; }
    this.rendering = true;
    let problem: string | undefined;
    try {
      void this.panel.webview.postMessage({ type: 'rendering', on: true });
      if (document.isDirty && !await document.save()) { throw new Error('The storyboard could not be saved.'); }
      if (!this.latest) { await this.refresh(); }
      const format = this.latest?.formats.find(f => f.name === name);
      if (!this.latest?.output || !format) { throw new Error(`There is no format '${name}'.`); }
      problem = await this.host.render(document.uri.fsPath, this.latest.output, format.declared ? name : undefined);
    } catch (err) {
      problem = err instanceof Error ? err.message : String(err);
    }
    this.rendering = false;
    void this.panel.webview.postMessage({ type: 'rendering', on: false });
    await this.refresh(problem === undefined && this.document === document);
    if (problem !== undefined) { this.say(`No video: ${problem}`); }
  }

  // ---- the page and the text ----

  private say(text: string): void {
    void this.panel.webview.postMessage({ type: 'error', text });
  }

  private follow(line: number): void {
    void this.panel.webview.postMessage({ type: 'follow', line });
  }

  private async reveal(line: number): Promise<void> {
    const column = vscode.window.visibleTextEditors
      .find(e => e.document === this.document)?.viewColumn ?? vscode.ViewColumn.One;
    const editor = await vscode.window.showTextDocument(this.document, column);
    const at = new vscode.Position(line, editor.document.lineAt(
      Math.min(line, editor.document.lineCount - 1)).firstNonWhitespaceCharacterIndex);
    editor.selection = new vscode.Selection(at, at);
    editor.revealRange(new vscode.Range(at, at), vscode.TextEditorRevealType.InCenterIfOutsideViewport);
  }
}

function page(nonce: string, source: string): string {
  return `<!doctype html><html><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data: ${source}; media-src ${source}; style-src 'unsafe-inline'; script-src 'nonce-${nonce}';">
<style>
body{padding:12px;color:var(--vscode-foreground);font-family:var(--vscode-font-family)}
[hidden]{display:none!important}
button,select{font:inherit;color:var(--vscode-button-secondaryForeground);background:var(--vscode-button-secondaryBackground);
  border:0;border-radius:3px;padding:4px 10px;cursor:pointer}
button:disabled{opacity:.5;cursor:default}
select{color:var(--vscode-dropdown-foreground);background:var(--vscode-dropdown-background)}
:focus-visible{outline:1px solid var(--vscode-focusBorder)}
#stage{position:relative;margin:0 auto;background:#000;overflow:hidden;border-radius:6px}
#picture{position:absolute;inset:0;background:#101418;overflow:hidden}
#stage img,#stage video{position:absolute;inset:0;width:100%;height:100%;display:block;object-fit:contain}
#caption{position:absolute;left:0;right:0;bottom:0;height:16.667%;display:grid;place-items:center;
  color:#fff;background:rgba(11,14,17,.85);white-space:pre;font-family:"Yu Gothic Medium","Hiragino Sans","Noto Sans CJK JP",sans-serif}
#controls{display:flex;gap:10px;align-items:center;margin:10px 0;flex-wrap:wrap}
#play{min-width:4.5em}
#clock{font-variant-numeric:tabular-nums}
#views{display:flex}
#views button{border-radius:0} #views button:first-child{border-radius:3px 0 0 3px} #views button:last-child{border-radius:0 3px 3px 0}
#views button[aria-pressed=true]{color:var(--vscode-button-foreground);background:var(--vscode-button-background)}
.over,#stale{color:var(--vscode-editorWarning-foreground)}
#stale{margin:0 0 10px}
#bar{position:relative;display:flex;height:34px;border-radius:4px;overflow:hidden;cursor:pointer;touch-action:none}
.shot{box-sizing:border-box;min-width:0;padding:8px 6px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;font-size:12px;
  color:var(--vscode-foreground);background:var(--vscode-editorWidget-background);border-right:2px solid var(--vscode-editor-background)}
.shot.on{color:var(--vscode-list-activeSelectionForeground);background:var(--vscode-list-activeSelectionBackground)}
.shot.error{border-bottom:3px solid var(--vscode-editorError-foreground)}
.shot.warning{border-bottom:3px solid var(--vscode-editorWarning-foreground)}
#head{position:absolute;top:0;bottom:0;width:2px;background:var(--vscode-focusBorder);pointer-events:none}
h2{font-size:1.1em;margin:14px 0 6px}
h2 small{font-weight:normal;color:var(--vscode-descriptionForeground)}
.row{display:grid;grid-template-columns:5.5em 1fr;gap:8px;padding:3px 4px;border-radius:3px;cursor:pointer}
.row:hover{background:var(--vscode-list-hoverBackground)}
.row b{font-weight:normal;color:var(--vscode-descriptionForeground)}
.row span{overflow-wrap:anywhere}
.error b{color:var(--vscode-editorError-foreground)} .warning b{color:var(--vscode-editorWarning-foreground)}
.information b{color:var(--vscode-editorInfo-foreground)}
#note:empty{display:none}
#note{margin-bottom:10px;color:var(--vscode-editorError-foreground)}
</style></head><body>
<div id="note" role="status"></div>
<div id="main" hidden>
<div id="stage"><div id="picture"><img id="card" alt=""><div id="caption" hidden></div></div>
<video id="video" playsinline loop hidden></video></div>
<div id="controls"><button id="play">Play</button><span id="clock"></span>
<select id="format" aria-label="Format"></select>
<span id="views"><button id="scenes">Scenes</button><button id="film-view">Video</button></span>
<button id="render">Render video</button></div>
<div id="stale" hidden>This video is older than the storyboard or its frames. Render it again to see them.</div>
<div id="bar"></div>
<div id="scene"></div><div id="film"></div>
</div>
<script nonce="${nonce}">
const vscode = acquireVsCodeApi(), $ = id => document.getElementById(id), video = $('video');
let message, format, uri, wanted, t = 0, playing = false, last = 0, drawn, view = 'scenes';

const at = () => {                       // the shot at time t
  const shots = format.shots;
  let i = shots.length - 1;
  while (i > 0 && shots[i].start > t) i--;
  return i;
};
const el = (tag, cls, text) => {
  const e = document.createElement(tag);
  if (cls) e.className = cls;
  if (text !== undefined) e.textContent = text;
  return e;
};
const row = (cls, name, text, line) => {
  const r = el('div', 'row ' + cls);
  r.append(el('b', '', name), el('span', '', text));
  r.onclick = () => vscode.postMessage({ type: 'reveal', line });
  return r;
};
const worst = findings => ['error', 'warning'].find(s => findings.some(f => f.severity === s)) || '';
const finding = f => row(f.severity, f.severity, f.message + ' (' + f.code + ')', f.line);

function choose(name) {
  format = message.formats.find(f => f.name === name) || message.formats[0];
  $('bar').replaceChildren(...format.shots.map(shot => {
    const scene = message.scenes[shot.scene];
    const s = el('div', 'shot ' + worst(scene.findings), scene.name);
    s.style.flex = Math.max(shot.seconds, 0.001) + ' 1 0';
    s.title = scene.name + ' ' + shot.seconds + 's';
    return s;
  }), Object.assign(el('div'), { id: 'head' }));
  t = Math.min(t, format.totalSeconds);
  look(view);
}

// The scenes, or the video when the format has one.
function look(at) {
  view = at === 'video' && format.video ? 'video' : 'scenes';
  const url = view === 'video' ? format.video.file.url : undefined;
  if (url !== video.dataset.url) {       // another video, or none: only then is it loaded anew
    video.pause();
    if (url && !playing) t = Math.max(t, Math.min(0.5, format.totalSeconds / 2)); // its first moment is black: it fades in
    if (url) { video.dataset.url = url; video.src = url; video.currentTime = t; }
    else { delete video.dataset.url; video.removeAttribute('src'); video.load(); }
  }
  video.hidden = view !== 'video';
  $('picture').hidden = view === 'video';
  $('stale').hidden = !(view === 'video' && format.video.stale);
  $('scenes').setAttribute('aria-pressed', view === 'scenes');
  $('film-view').setAttribute('aria-pressed', view === 'video');
  $('film-view').disabled = !format.video;
  $('film-view').title = format.video ? '' : 'No video of this format yet: render it.';
  if (view === 'video' && playing) start();
  size();
  drawn = undefined;
  draw();
}

function size() {                        // as wide as the panel, and no taller than most of it
  if (!format) return;
  const width = Math.min(document.body.clientWidth - 24, innerHeight * 0.62 * format.width / format.height);
  $('stage').style.width = width + 'px';
  $('stage').style.height = width * format.height / format.width + 'px';
  caption();
}
function caption() {
  const shot = format.shots[at()];
  if (shot) $('caption').style.fontSize = shot.captionSize * parseFloat($('stage').style.width) / format.width + 'px';
}

function draw() {
  const i = at(), shot = format.shots[i], total = format.totalSeconds;
  const over = format.budgetSeconds != null && Math.abs(total - format.budgetSeconds) > 0.5;
  $('clock').textContent = t.toFixed(1) + ' / ' + total + 's' + (over ? ' (format: ' + format.budgetSeconds + 's)' : '');
  $('clock').className = over ? 'over' : '';
  $('head').style.left = (total > 0 ? t / total * 100 : 0) + '%';
  $('card').hidden = !shot;
  if (shot) {                            // the renderer's fades (0.4 s in, 0.4 s out) and its camera on a frame
    const into = t - shot.start, part = shot.seconds > 0 ? Math.min(1, into / shot.seconds) : 0;
    $('card').style.opacity = playing ? Math.max(0, Math.min(1, into / 0.4, (shot.seconds - into) / 0.4)) : 1;
    $('card').style.transform = !shot.frame ? '' : shot.camera === 'push' ? 'scale(' + (1 + 0.15 * part) + ')'
      : shot.camera === 'pull' ? 'scale(' + (1.15 - 0.15 * part) + ')' : '';
  }
  if (drawn === i) return;
  drawn = i;
  document.querySelectorAll('.shot').forEach((s, n) => s.classList.toggle('on', n === i));
  $('scene').replaceChildren();
  $('caption').hidden = !(shot && shot.frame && shot.caption);
  if (!shot) return;
  const scene = message.scenes[shot.scene];
  $('card').src = shot.frame ? shot.frame.url : 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(shot.svg);
  $('card').alt = scene.name;
  $('caption').textContent = shot.caption || '';
  caption();
  const heading = el('h2', '', scene.name + ' · ' + shot.seconds + 's ');
  heading.append(el('small', '', shot.clip ? 'recorded clip (played in the video)' : shot.frame ? 'recorded screen' : 'storyboard card'));
  $('scene').append(heading, ...scene.findings.map(finding),
    ...scene.clauses.map(c => row('', c.keyword, c.text, c.line)));
}

function go(time) {
  t = time;
  if (view === 'video') video.currentTime = t;
  draw();
}

function follow(line) {                  // the scene at the cursor
  if (!format || playing || line === undefined) return;
  const scene = message.scenes.findIndex(s => line >= s.line && line <= s.lastLine);
  const shot = format.shots.find(s => s.scene === scene);
  if (shot && format.shots[at()] !== shot) go(shot.start);
}

function start() {
  video.play().catch(e => { if (e.name !== 'AbortError') { play(false); $('note').textContent = 'The video cannot be played: ' + e.message; } });
}
function play(on) {
  if (on === playing || (on && !(format.totalSeconds > 0))) return;
  playing = on;
  $('play').textContent = playing ? 'Pause' : 'Play';
  last = performance.now();
  if (view === 'video') { if (playing) start(); else video.pause(); }
  if (playing) requestAnimationFrame(tick); else draw();
}
function tick(now) {
  if (!playing) return;
  if (view === 'video') t = Math.min(video.currentTime, format.totalSeconds);
  else {
    t += Math.max(0, now - last) / 1000;
    if (t >= format.totalSeconds) t = 0; // a loop, as the GIF is
  }
  last = now;
  draw();
  requestAnimationFrame(tick);
}
$('play').onclick = () => play(!playing);
$('scenes').onclick = () => look('scenes');
$('film-view').onclick = () => look('video');
$('render').onclick = () => vscode.postMessage({ type: 'render', format: format.name });
$('format').onchange = e => { wanted = e.target.value; choose(wanted); };
video.onerror = () => { if (video.dataset.url) $('note').textContent = 'The video cannot be played: ' + (video.error ? video.error.message : ''); };

const seek = e => {
  const box = $('bar').getBoundingClientRect();
  go(Math.max(0, Math.min(1, (e.clientX - box.left) / box.width)) * format.totalSeconds);
};
$('bar').onpointerdown = e => { $('bar').setPointerCapture(e.pointerId); seek(e); };
$('bar').onpointermove = e => { if ($('bar').hasPointerCapture(e.pointerId)) seek(e); };
$('bar').ondblclick = () => {
  const shot = format.shots[at()];
  if (shot) vscode.postMessage({ type: 'reveal', line: message.scenes[shot.scene].line });
};
addEventListener('resize', size);

const rendering = on => { $('render').disabled = on; $('render').textContent = on ? 'Rendering…' : 'Render video'; };
addEventListener('message', ({ data }) => {
  if (data.type === 'follow') { follow(data.line); return; }
  if (data.type === 'rendering') { rendering(data.on); if (data.on) $('note').textContent = ''; return; }
  if (data.type === 'error') { $('note').textContent = data.text; return; }
  if (data.type !== 'preview') return;
  if (uri !== data.uri) { play(false); t = 0; wanted = undefined; view = 'scenes'; uri = data.uri; $('note').textContent = ''; }
  message = data.message;
  rendering(data.rendering);
  $('main').hidden = false;
  $('format').replaceChildren(...message.formats.map(f =>
    Object.assign(el('option', '', f.name + ' ' + (f.aspect || '')), { value: f.name })));
  if (data.showVideo) { view = 'video'; t = 0; }
  choose(wanted);
  $('format').value = format.name;
  $('film').replaceChildren(...(message.findings.length ? [el('h2', '', 'Film')] : []),
    ...message.findings.map(finding));
  if (!data.showVideo) follow(data.line);
});
vscode.postMessage({ type: 'ready' });
</script></body></html>`;
}
