import { spawn } from 'node:child_process';
import { EventEmitter } from 'node:events';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');
const BRIDGE_EXE = path.join(PROJECT_ROOT, 'bin', 'WinBridge.exe');

export class WinBridge extends EventEmitter {
  constructor() {
    super();
    this.proc = null;
    this.reqSeq = 1;
    this.pending = new Map();
    this.stdoutBuf = '';
    this.ready = false;
    this.hotkeys = {};
    this.stopping = false;
  }

  async start() {
    if (!fs.existsSync(BRIDGE_EXE)) {
      throw new Error(`WinBridge executable missing at ${BRIDGE_EXE}. Run npm run build:bridge first.`);
    }
    if (this.proc) return;

    this.stopping = false;
    this.proc = spawn(BRIDGE_EXE, [], {
      cwd: PROJECT_ROOT,
      stdio: ['pipe', 'pipe', 'pipe'],
      windowsHide: true
    });

    this.proc.stdout.setEncoding('utf8');
    this.proc.stdout.on('data', (chunk) => this._onData(chunk));
    this.proc.stderr.setEncoding('utf8');
    this.proc.stderr.on('data', (errChunk) => {
      this.emit('log', { level: 'warn', message: errChunk.trim() });
    });

    this.proc.on('exit', (code) => {
      this.ready = false;
      this.proc = null;
      for (const [, entry] of this.pending) {
        clearTimeout(entry.timer);
        entry.reject(new Error(`WinBridge exited with code ${code}`));
      }
      this.pending.clear();
      if (!this.stopping) {
        setTimeout(() => this.start().catch(() => {}), 1000);
      }
    });

    await new Promise((resolve) => {
      const onReady = () => {
        clearTimeout(fallback);
        resolve();
      };
      const fallback = setTimeout(() => {
        this.off('ready', onReady);
        resolve();
      }, 1500);
      this.once('ready', onReady);
    });
  }

  _onData(chunk) {
    this.stdoutBuf += chunk;
    let idx;
    while ((idx = this.stdoutBuf.indexOf('\n')) >= 0) {
      const rawLine = this.stdoutBuf.slice(0, idx).trim();
      this.stdoutBuf = this.stdoutBuf.slice(idx + 1);
      if (!rawLine) continue;

      let msg;
      try {
        msg = JSON.parse(rawLine);
      } catch {
        continue;
      }

      if (msg.event === 'ready') {
        this.ready = true;
        this.emit('ready', msg);
        continue;
      }
      if (msg.event === 'hotkeys_registered') {
        this.hotkeys = msg;
        this.emit('hotkeys', msg);
        continue;
      }
      if (msg.event === 'hotkey') {
        this.emit('hotkey', msg.action);
        continue;
      }

      if (msg.id && this.pending.has(String(msg.id))) {
        const entry = this.pending.get(String(msg.id));
        this.pending.delete(String(msg.id));
        clearTimeout(entry.timer);
        if (msg.ok === false) {
          entry.reject(new Error(msg.error || 'WinBridge command failed'));
        } else {
          entry.resolve(msg);
        }
      }
    }
  }

  async send(cmd, params = {}, timeoutMs = 12000) {
    if (!this.proc) {
      await this.start();
    }
    const id = String(this.reqSeq++);
    const payload = JSON.stringify({ ...params, cmd, id }) + '\n';

    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`WinBridge timeout on command "${cmd}"`));
      }, timeoutMs);

      this.pending.set(id, { resolve, reject, timer });
      this.proc.stdin.write(payload, 'utf8', (err) => {
        if (err) {
          clearTimeout(timer);
          this.pending.delete(id);
          reject(err);
        }
      });
    });
  }

  stop() {
    this.stopping = true;
    if (this.proc) {
      try {
        this.proc.kill();
      } catch {}
      this.proc = null;
    }
  }
}
