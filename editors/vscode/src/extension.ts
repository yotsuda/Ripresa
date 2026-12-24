import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient, TransportKind } from 'vscode-languageclient/node';
import { Gesture, Hand, until, notTooLate } from './hand';
import { Preview, PreviewMessage } from './preview';
import { render } from './render';

let client: LanguageClient | undefined;
let started: Promise<void> | undefined;
let serverFolder: string | undefined;
let output: vscode.OutputChannel | undefined;
let preview: Preview | undefined;

export function activate(context: vscode.ExtensionContext): void {
  context.subscriptions.push(
    vscode.commands.registerCommand('ripresa.preview', () => openPreview(context)),
    vscode.commands.registerCommand('ripresa.shoot', () => shoot()),
    vscode.commands.registerCommand('ripresa.record', () => record()));

  // A window `ripresa record --launch` opened: it is there to be filmed, and for nothing else.
  if (process.env.RIPRESA_PLAN) { void film(vscode.Uri.file(process.env.RIPRESA_PLAN)); return; }

  const server = serverPath(context);
  if (server) {
    serverFolder = path.dirname(server);
    client = new LanguageClient(
      'ripresa', 'Ripresa Language Server',
      { command: server, transport: TransportKind.stdio },
      { documentSelector: [{ scheme: 'file', language: 'ripresa' }, { scheme: 'untitled', language: 'ripresa' }] });
    started = client.start();
    started.catch(() => undefined); // the client reports it; the preview says it too
  }
}

export function deactivate(): Thenable<void> | undefined {
  return client?.stop();
}

/** The preview beside the editor, for the active .ripresa document. */
function openPreview(context: vscode.ExtensionContext): void {
  const document = vscode.window.activeTextEditor?.document;
  if (document?.languageId !== 'ripresa') {
    void vscode.window.showInformationMessage('Open a .ripresa file first.');
    return;
  }
  if (preview) { preview.show(document); return; }
  preview = new Preview(document, {
    ask: async (text, file) => {
      if (!client || !started) { throw new Error('The Ripresa language server was not found, so there is no preview.'); }
      await started;
      return client.sendRequest<PreviewMessage>('ripresa/preview', { text, path: file });
    },
    render: async (storyboard, folder, format) => {
      const cli = cliPath(context);
      if (!cli) { return 'the ripresa command was not found beside the language server.'; }
      output ??= vscode.window.createOutputChannel('Ripresa');
      output.appendLine(`render ${storyboard} -> ${folder}`);
      return render({ cli, storyboard, output: folder, format }, text => output!.append(text));
    },
  }, () => { preview = undefined; });
}

/** The ripresa command: it ships beside the language server; in development, the repository's own build. */
function cliPath(context: vscode.ExtensionContext): string | undefined {
  const exe = process.platform === 'win32' ? 'Ripresa.Cli.exe' : 'Ripresa.Cli';
  return [
    ...(serverFolder ? [serverFolder] : []),
    path.join(context.extensionPath, '..', '..', 'src', 'Ripresa.Cli', 'bin', 'Debug', 'net8.0'),
  ].map(dir => path.join(dir, exe)).find(file => fs.existsSync(file));
}

/** The server to start: the one the setting names, else the one in the extension, else the repository's own build. */
function serverPath(context: vscode.ExtensionContext): string | undefined {
  const exe = process.platform === 'win32' ? 'Ripresa.LanguageServer.exe' : 'Ripresa.LanguageServer';
  const configured = vscode.workspace.getConfiguration('ripresa').get<string>('languageServerPath');
  if (configured && fs.existsSync(configured)) { return configured; }
  const source = [
    path.join(context.extensionPath, 'server'),
    path.join(context.extensionPath, '..', '..', 'src', 'Ripresa.LanguageServer', 'bin', 'Debug', 'net8.0'),
  ].find(dir => fs.existsSync(path.join(dir, exe)));
  if (!source) { return undefined; }

  // The next build or reinstall overwrites it, and a running file cannot be overwritten on Windows: it runs
  // from a copy. Copies whose window is gone are cleared.
  const shadowRoot = path.join(os.tmpdir(), 'ripresa-lsp-shadow');
  const alive = (pid: number): boolean => {
    try { process.kill(pid, 0); return true; } catch (e) { return (e as NodeJS.ErrnoException).code === 'EPERM'; }
  };
  for (const old of fs.existsSync(shadowRoot) ? fs.readdirSync(shadowRoot) : []) {
    const owner = Number(old.split('-')[0]);
    if (Number.isInteger(owner) && owner > 0 && owner !== process.pid && alive(owner)) { continue; }
    try { fs.rmSync(path.join(shadowRoot, old), { recursive: true, force: true }); } catch { /* still held: next time */ }
  }
  const shadow = path.join(shadowRoot, `${process.pid}-${Date.now()}`);
  fs.cpSync(source, shadow, { recursive: true });
  return path.join(shadow, exe);
}

// Primary capture inside VS Code: execute a plan.json produced by
// `ripresa shoot --dry-run` (or a real shoot) against this window, so the
// product under film is driven through the real editor. Every step is
// appended to events.jsonl beside the plan. Screenshots are not taken here:
// the VS Code API cannot capture its own window; that belongs to the
// external recorder that consumes the same event log.
interface PlanStep {
  index: number; scene: string; kind: string; action: string;
  text: string; strings: string[]; sceneStartSeconds: number; sceneSeconds: number;
  gesture?: Gesture | null;
}

// One line of events.jsonl, the same shape as `ripresa shoot` writes.
function event(step: PlanStep, ok: boolean, message: string): string {
  return JSON.stringify({
    index: step.index, scene: step.scene, atSeconds: step.sceneStartSeconds,
    kind: step.kind, action: step.action, text: step.text, ok, message,
  });
}

async function shoot(): Promise<void> {
  const picked = await vscode.window.showOpenDialog({
    canSelectMany: false, filters: { 'Ripresa plan': ['json'] },
    title: 'Select plan.json to shoot',
  });
  if (!picked?.length) { return; }
  const planUri = picked[0];
  const plan = JSON.parse(
    Buffer.from(await vscode.workspace.fs.readFile(planUri)).toString('utf8')) as
    { film: string; steps: PlanStep[] };
  const base = vscode.Uri.joinPath(planUri, '..');
  const events: string[] = [];
  for (const step of plan.steps) {
    let ok = true; let message = 'recorded';
    try {
      if (step.kind === 'do' && step.action === 'vscode.open' && step.strings[0]) {
        const doc = await vscode.workspace.openTextDocument(
          vscode.Uri.joinPath(base, step.strings[0]));
        await vscode.window.showTextDocument(doc, { preview: false });
        message = `opened ${step.strings[0]}`;
      } else if (step.kind === 'do' && step.action === 'vscode.command' && step.strings[0]) {
        await vscode.commands.executeCommand(step.strings[0]);
        message = `ran command ${step.strings[0]}`;
      } else if (step.kind === 'do' && (step.action === 'copy' || step.action === 'replace')
                 && step.strings.length >= 2) {
        const src = vscode.Uri.joinPath(base, step.action === 'copy' ? step.strings[0] : step.strings[1]);
        let dst = vscode.Uri.joinPath(base, step.action === 'copy' ? step.strings[1] : step.strings[0]);
        if (step.action === 'copy' && step.strings[1].endsWith('/')) {
          dst = vscode.Uri.joinPath(dst, step.strings[0].split('/').pop() ?? '');
        }
        await vscode.workspace.fs.copy(src, dst, { overwrite: true });
        message = `${step.action} done`;
      } else if (step.kind === 'expect') {
        // Expectations about the product (check passes, diagnostics) need the
        // product's own API; until then the shoot stops rather than guessing.
        ok = false; message = `expect '${step.text}' not observable from the editor API yet`;
      } else if (step.kind === 'do') {
        ok = false; message = `'${step.action}' needs its own adapter; not filmed`;
      }
    } catch (err) {
      ok = false; message = err instanceof Error ? err.message : String(err);
    }
    events.push(event(step, ok, message));
    if (!ok) { break; }
  }
  await vscode.workspace.fs.writeFile(
    vscode.Uri.joinPath(base, 'events.jsonl'),
    Buffer.from(events.join('\n') + '\n', 'utf8'));
  void vscode.window.showInformationMessage(
    `Ripresa shoot: ${events.length} of ${plan.steps.length} steps; see events.jsonl`);
}
// Recording replay: at each scene boundary write a marker and wait for the
// external recorder's ack, so it can photograph the scene while it is on
// screen: markers/<scene>.ready -> frames/<scene>.png -> markers/<scene>.ack;
// markers/done or markers/failed at the end. File actions and expects go to
// the recorder, whose adapter can observe the product:
// markers/step-<n>.request -> markers/step-<n>.result. A step it cannot do or
// observe stops the replay. See Record.cs in the core.
async function record(): Promise<void> {
  const picked = await vscode.window.showOpenDialog({
    canSelectMany: false, filters: { 'Ripresa plan': ['json'] },
    title: 'Select plan.json in the record output directory',
  });
  if (!picked?.length) { return; }
  await replay(picked[0]);
}

/** Nothing but the product is on film: the side bars and messages go before the first scene. */
async function film(planUri: vscode.Uri): Promise<void> {
  for (const command of ['workbench.action.closeSidebar', 'workbench.action.closeAuxiliaryBar',
    'workbench.action.closePanel', 'workbench.action.closeAllEditors',
    'notifications.toggleDoNotDisturbMode', 'notifications.clearAll']) {
    await vscode.commands.executeCommand(command);
  }
  await replay(planUri);
}

async function replay(planUri: vscode.Uri): Promise<void> {
  const plan = JSON.parse(
    Buffer.from(await vscode.workspace.fs.readFile(planUri)).toString('utf8')) as
    { film: string; workspace?: string; filming?: string[] | null; steps: PlanStep[] };
  if (!plan.workspace) {
    void vscode.window.showErrorMessage(
      'This plan.json names no sandbox. Pick the one that ripresa record wrote.');
    return;
  }
  const workspace = vscode.Uri.file(plan.workspace);
  const base = vscode.Uri.joinPath(planUri, '..');
  const markers = vscode.Uri.joinPath(base, 'markers');
  await vscode.workspace.fs.createDirectory(markers);
  const events: string[] = [];

  const mark = (name: string, text: string): Thenable<void> =>
    vscode.workspace.fs.writeFile(vscode.Uri.joinPath(markers, name), Buffer.from(text));
  const waitFor = async (uri: vscode.Uri, seconds: number, what: string): Promise<void> => {
    for (let i = 0; i < seconds * 10; i++) {
      try { await vscode.workspace.fs.stat(uri); return; }
      catch { await new Promise(r => setTimeout(r, 100)); }
    }
    throw new Error(what);
  };
  const askRecorder = async (index: number, at = 'request'): Promise<{ ok: boolean; message: string }> => {
    await mark(`step-${index}.request`, at);
    const result = vscode.Uri.joinPath(markers, `step-${index}.result`);
    // Read, not only looked for: a file just put there can still be held for a moment (by a virus scanner, say).
    for (let i = 0; i < 9000; i++) {
      try { return JSON.parse(Buffer.from(await vscode.workspace.fs.readFile(result)).toString('utf8')); }
      catch { await new Promise(r => setTimeout(r, 100)); }
    }
    throw new Error(`the recorder did not answer step ${index}`);
  };
  const hand = new Hand();
  let began: number | undefined; // when the scene being filmed started; undefined while no camera runs
  // What is cut out of the scene moves its beginning, so that every later time is one of the film.
  let filmedFrom: number | undefined;
  let cuts: [from: number, to: number][] = [];
  const waitAndCut = async (step: PlanStep): Promise<{ ok: boolean; message: string }> => {
    const from = Date.now();
    const answer = await askRecorder(step.index, 'rolling');
    // Of three seconds (Awaited.Seen) some are left for what is found to be drawn.
    const [first, last] = [1500, 1000];
    const to = Date.now() - last;
    if (answer.ok && to - from > first + 100) {
      cuts.push([from + first, to]);
      began! += to - from - first;
      answer.message += `; ${((to - from - first) / 1000).toFixed(1)} s of it are cut out`;
    }
    return answer;
  };
  const roll = async (scene: string): Promise<void> => {
    await mark(`${scene}.roll`, 'roll');
    await waitFor(vscode.Uri.joinPath(markers, `${scene}.rolling`), 60, `the camera did not start for scene '${scene}'`);
    began = filmedFrom = Date.now() + 200;
    cuts = [];
  };
  const finishScene = async (scene: string, seconds: number): Promise<void> => {
    if (began !== undefined) { await until(began + seconds * 1000 + 300); await hand.save(); }
    else { await until(Date.now() + 500); } // let the window finish drawing
    if (began !== undefined) {
      await vscode.workspace.fs.writeFile(vscode.Uri.joinPath(base, 'frames', `${scene}.times.json`), Buffer.from(JSON.stringify(hand.times)));
      hand.times = [];
    }
    if (began !== undefined && cuts.length > 0) { await mark(`${scene}.cuts`, JSON.stringify(cuts)); }
    await mark(`${scene}.ready`, String(filmedFrom ?? 'ready'));
    began = filmedFrom = undefined;
    // The product may still be at work, and the clip is made on the same machine.
    await waitFor(vscode.Uri.joinPath(markers, `${scene}.ack`), 300,
      `recorder did not ack scene '${scene}'`);
  };

  // Scenes filmed before and still good are gone through quickly, for what they leave behind; after the last one to
  // film there is nothing to do.
  const quick = (scene: string): boolean => !!plan.filming && !plan.filming.includes(scene);
  const steps = plan.steps.slice(0, plan.steps.reduce((end, s, i) => quick(s.scene) ? end : i + 1, 0));
  // Done by the recorder, in the window itself.
  const used = (step: PlanStep): boolean => ['click', 'right-click', 'choose'].includes(step.gesture?.action ?? '');
  // A command that asks something ends when it is answered, by what the storyboard does next.
  const run = (step: PlanStep): Promise<unknown> => hand.save().then(() => Promise.race([
    vscode.commands.executeCommand(step.strings[0], ...hand.arguments(step.strings.slice(1))), until(Date.now() + 10000)]));
  const doQuickly = async (step: PlanStep): Promise<{ ok: boolean; message: string }> => {
    let done = { ok: true, message: 'done quickly' };
    if (step.kind !== 'do' || step.gesture?.action === 'point') { return done; }
    if (used(step)) {
      done = await askRecorder(step.index);
      if (done.ok) { await until(Date.now() + 800); await hand.save(); }
    } else if (step.gesture) {
      await hand.perform(step.gesture);
      await hand.save();
    } else if (step.action === 'terminal.open') {
      hand.openTerminal(step.strings[0], step.strings[1], step.strings.slice(2));
      await until(Date.now() + 1000);
    } else if (step.action === 'vscode.command' && step.strings[0]) {
      await run(step);
      await until(Date.now() + 1000);
    } else { done = await askAndOpen(step); }
    return done;
  };
  const askAndOpen = async (step: PlanStep): Promise<{ ok: boolean; message: string }> => {
    // Saved when somebody looks, not after every gesture: that takes time the next one needs.
    await hand.save();
    const answer = await askRecorder(step.index);
    if (answer.ok && step.action === 'vscode.open') {
      const doc = await vscode.workspace.openTextDocument(vscode.Uri.joinPath(workspace, step.strings[0]));
      await vscode.window.showTextDocument(doc, { preview: false });
      hand.opened(doc);
    }
    return answer;
  };

  let currentScene = '', currentSeconds = 0;
  let failure: string | undefined;
  try {
    for (const step of steps) {
      if (currentScene && step.scene !== currentScene && !quick(currentScene)) {
        await finishScene(currentScene, currentSeconds);
      }
      currentScene = step.scene; currentSeconds = step.sceneSeconds;
      let ok = true; let message = 'recorded';
      try {
        if (quick(step.scene)) {
          ({ ok, message } = await doQuickly(step));
        } else if (step.gesture) {
          // The camera starts with the first gesture: what comes before it only sets the scene.
          if (began === undefined) { await roll(step.scene); }
          if (used(step)) {
            // The recorder does it, in the window itself.
            const at = await notTooLate(began!, step.gesture.beats[0]);
            hand.times.push([at]);
            ({ ok, message } = await askRecorder(step.index, String(at)));
            // The product may write what was chosen into the file.
            if (ok) { await until(Date.now() + 800); await hand.save(); }
          } else if (step.gesture.action === 'point') {
            // The recorder looks for it; what comes next waits until the viewer has seen it.
            const [from, to] = step.gesture.beats;
            const at = await notTooLate(began!, from);
            hand.times.push([at, at + to - from]);
            ({ ok, message } = await askRecorder(step.index, String(at)));
            if (ok) { await until(Date.now() + (to - from) * 1000); }
          } else {
            message = await hand.perform(step.gesture, began!);
            // The camera of the film may go there: the recorder sees where it is.
            if (step.gesture.action !== 'press' && !hand.inTerminal) {
              const times = hand.times[hand.times.length - 1];
              await mark(`step-${step.index}.hand`, JSON.stringify([times[0], times[times.length - 1]]));
            }
          }
        } else if (step.kind === 'do' && step.action === 'wait' && began !== undefined) {
          ({ ok, message } = await waitAndCut(step));
        } else if (step.kind === 'do' && step.action === 'terminal.open') {
          hand.openTerminal(step.strings[0], step.strings[1], step.strings.slice(2));
          message = `opened terminal "${step.strings[0]}"`;
          if (began === undefined) { await until(Date.now() + 2000); }
        } else if (step.kind === 'do' && step.action === 'vscode.command' && step.strings[0]) {
          await run(step);
          message = `ran command ${step.strings[0]}`;
          // No command says when what it opened is drawn; for a filmed scene the camera waits for that as well.
          if (began === undefined) { await until(Date.now() + 3000); }
        } else if (step.kind === 'do' || step.kind === 'expect') {
          ({ ok, message } = await askAndOpen(step));
        }
      } catch (err) {
        ok = false; message = err instanceof Error ? err.message : String(err);
      }
      if (!quick(step.scene) || !ok) { events.push(event(step, ok, message)); }
      if (!ok) { throw new Error(message); }
    }
    if (currentScene) { await finishScene(currentScene, currentSeconds); }
  } catch (err) {
    failure = err instanceof Error ? err.message : String(err);
  }
  // The log first: the recorder ends as soon as it sees done or failed.
  await vscode.workspace.fs.writeFile(
    vscode.Uri.joinPath(base, 'events.jsonl'), Buffer.from(events.join('\n') + '\n'));
  if (failure === undefined) {
    await mark('done', 'done');
    void vscode.window.showInformationMessage('Ripresa record: done.');
  } else {
    await mark('failed', failure);
    void vscode.window.showErrorMessage(`Ripresa record stopped: ${failure}`);
  }
}
