import * as vscode from 'vscode';

/** A gesture of the plan (Gestures.cs): what to do, and when, in seconds from the scene's start. */
export interface Gesture { action: string; target?: string | null; text: string; times: number; beats: number[] }

/** VS Code's own keys: no extension declares them, so they are named here. */
const ownKeys: Record<string, [command: string, argument?: unknown]> = {
  'enter': ['type', { text: '\n' }],
  'tab': ['tab'],
  'escape': ['hideSuggestWidget'],
  'backspace': ['deleteLeft'],
  'delete': ['deleteRight'],
  'up': ['cursorUp'], 'down': ['cursorDown'], 'left': ['cursorLeft'], 'right': ['cursorRight'],
  'home': ['cursorHome'], 'end': ['cursorEnd'],
  'ctrl+z': ['undo'], 'ctrl+y': ['redo'],
};

/**
 * Does the storyboard's gestures in the real editor. A key is not sent to the window: the command bound to it is run,
 * so it reaches this editor whatever window has the focus.
 */
export class Hand {
  private document: vscode.TextDocument | undefined;

  /** When each gesture of the scene really happened, in seconds from its start: the renderer shows the keys by it. */
  times: number[][] = [];

  /** The file opened last: the gestures are done in it. */
  opened(document: vscode.TextDocument): void { this.document = document; }

  /** Without a start nobody is watching: it is done at once, and no times are kept. */
  async perform(gesture: Gesture, startMs?: number): Promise<string> {
    const editor = await this.editor();
    const done: number[] = [];
    if (startMs !== undefined) { this.times.push(done); }
    const inTime = async (beat: number) => { if (startMs !== undefined) { done.push(await notTooLate(startMs, beat)); } };
    if (gesture.action === 'select' || gesture.action === 'go') {
      const place = this.place(editor.document, gesture);
      await inTime(gesture.beats[0]);
      editor.selection = place;
      editor.revealRange(place, vscode.TextEditorRevealType.InCenterIfOutsideViewport);
      return `${gesture.action} at line ${place.start.line + 1}`;
    }
    const before = editor.document.getText();
    if (gesture.action === 'type') {
      const characters = gesture.text.split('');
      for (let i = 0; i < characters.length;) {
        // An editor that takes longer for a character than the next one waits is given all that are due by now.
        const first = i;
        await inTime(gesture.beats[i++]);
        while (i < characters.length && (startMs ?? 0) + gesture.beats[i] * 1000 <= Date.now()) { await inTime(gesture.beats[i++]); }
        await vscode.commands.executeCommand('type', { text: characters.slice(first, i).join('') });
      }
    } else {
      const [command, argument] = this.command(gesture.text, editor.document.languageId);
      for (const beat of gesture.beats) {
        await inTime(beat);
        await vscode.commands.executeCommand(command, argument);
      }
    }
    const changed = editor.document.getText() !== before;
    if (gesture.action === 'type' && !changed) { throw new Error(`typing "${gesture.text}" changed nothing; leave the window being filmed in front`); }
    return `${gesture.action} "${gesture.text}": line ${editor.selection.active.line + 1} is now `
      + editor.document.lineAt(editor.selection.active.line).text.trim();
  }

  /** The arguments of a do vscode.command: "{file}" is the file opened last, as a URI. */
  arguments(given: string[]): string[] {
    return given.map(a => a === '{file}' ? this.document?.uri.toString() ?? a : a);
  }

  /** What was typed reaches the file, where the recorder's adapters look. */
  async save(): Promise<void> {
    if (this.document?.isDirty && !await this.document.save()) { throw new Error('the file could not be saved'); }
  }

  private async editor(): Promise<vscode.TextEditor> {
    const document = this.document;
    if (!document) { throw new Error('no file is open: write do open "..." first'); }
    // Every time: a preview opened beside it may hold the focus while the editor is still the active one, and
    // typing goes to the focus.
    const shown = vscode.window.visibleTextEditors.find(e => e.document === document);
    return vscode.window.showTextDocument(document, { viewColumn: shown?.viewColumn ?? vscode.ViewColumn.One, preview: false });
  }

  private place(document: vscode.TextDocument, gesture: Gesture): vscode.Selection {
    const text = document.getText();
    const at = text.indexOf(gesture.text);
    if (at < 0) { throw new Error(`"${gesture.text}" is not in the file`); }
    if (text.indexOf(gesture.text, at + 1) >= 0) { throw new Error(`"${gesture.text}" is in the file more than once`); }
    const start = document.positionAt(at), end = document.positionAt(at + gesture.text.length);
    if (gesture.target === 'after') { return new vscode.Selection(end, end); }
    if (gesture.target === 'before') { return new vscode.Selection(start, start); }
    if (gesture.target === 'line') {
      const line = document.lineAt(start.line);
      return new vscode.Selection(start.line, line.firstNonWhitespaceCharacterIndex, start.line, line.text.length);
    }
    return new vscode.Selection(start, end);
  }

  private command(key: string, language: string): [string, unknown?] {
    const wanted = normal(key);
    type Binding = { key?: string; win?: string; command: string; when?: string };
    const speaks = (e: vscode.Extension<unknown>) => (e.packageJSON.contributes?.languages ?? []).some((l: { id: string }) => l.id === language);
    const commands = new Set(vscode.extensions.all
      .flatMap(e => [(e.packageJSON.contributes?.keybindings ?? []) as Binding | Binding[]].flat()
        .map(b => ({ ...b, own: speaks(e) })))
      .filter(b => normal((process.platform === 'win32' ? b.win : undefined) ?? b.key ?? '') === wanted)
      // For this language, not for another one's editor or for a view. An extension of the language may name only
      // a state of its own beside the focus of the text (Soro: `editorTextFocus && soro.onChartHead`).
      .filter(b => new RegExp(`editorLangId\\s*==\\s*'?${language}\\b`).test(b.when ?? '')
        || (b.own && /\beditorTextFocus\b/.test(b.when ?? '') && !/editorLangId|resourceExtname/.test(b.when ?? '')))
      .map(b => b.command));
    if (commands.size === 1) { return [[...commands][0]]; }
    if (commands.size > 1) { throw new Error(`"${key}" is bound to more than one command here: ${[...commands].join(', ')}`); }
    if (ownKeys[wanted]) { return ownKeys[wanted]; }
    throw new Error(`no extension binds "${key}" for ${language}; write do vscode.command "..." instead`);
  }
}

/** The same key however it is written: the modifiers in one order. */
function normal(key: string): string {
  const parts = key.toLowerCase().replace(/\s+/g, '').split('+');
  return [...parts.slice(0, -1).sort(), parts[parts.length - 1]].join('+');
}

/** Waits for a beat and says when it really was. A little late is recorded; a lot, and the scene ends too soon. */
export async function notTooLate(startMs: number, beat: number): Promise<number> {
  await until(startMs + beat * 1000);
  const at = (Date.now() - startMs) / 1000;
  if (at - beat > 1.5) { throw new Error(`the editor did not answer for ${(at - beat).toFixed(1)} s, so this take is no good; film it again`); }
  return at;
}

export async function until(ms: number): Promise<void> {
  const left = ms - Date.now();
  if (left > 0) { await new Promise(r => setTimeout(r, left)); }
}
