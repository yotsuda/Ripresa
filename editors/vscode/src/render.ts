import { spawn } from 'child_process';
import * as fs from 'fs';
import * as path from 'path';

export interface RenderRequest {
  cli: string;
  storyboard: string;
  output: string;
  /** Undefined when the storyboard declares no format. */
  format?: string;
}

/**
 * `ripresa render` of one format, with the recorded frames and the event log of the output folder when they are
 * there. Resolves to what went wrong, or to undefined; everything the command prints goes to `log`.
 */
export function render(request: RenderRequest, log: (text: string) => void): Promise<string | undefined> {
  const args = ['render', request.storyboard, '--out', request.output];
  if (request.format !== undefined) { args.push('--format', request.format); }
  const frames = path.join(request.output, 'frames');
  if (fs.existsSync(frames)) { args.push('--frames', frames); }
  const events = path.join(request.output, 'events.jsonl');
  if (fs.existsSync(events)) { args.push('--events', events); }

  return new Promise(resolve => {
    let said = '';
    const child = spawn(request.cli, args,
      { cwd: path.dirname(request.storyboard), stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true });
    const hear = (chunk: Buffer): void => { said += chunk.toString('utf8'); log(chunk.toString('utf8')); };
    child.stdout.on('data', hear);
    child.stderr.on('data', hear);
    child.on('error', err => resolve(err.message));
    child.on('close', code => {
      // Without ffmpeg the command ends well, having made everything but the video.
      if (said.includes('ffmpeg not found')) { resolve('ffmpeg was not found, so no video was made. Install it and restart VS Code.'); }
      else if (code !== 0) { resolve(said.trim().split('\n').pop()?.trim() || `ripresa render ended with ${code}`); }
      else { resolve(undefined); }
    });
  });
}
