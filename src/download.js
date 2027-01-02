import fs from 'node:fs';
import fsp from 'node:fs/promises';
import path from 'node:path';
import { Readable } from 'node:stream';
import { pipeline } from 'node:stream/promises';

/**
 * Downloads a large file and continues where it stopped, so closing the laptop lid in the middle of 650 MB is not a
 * disaster. The file only gets its real name once it is complete.
 * @param {(receivedBytes: number, totalBytes: number) => void} onProgress
 */
export async function downloadFile(url, target, onProgress = () => {}) {
  if (fs.existsSync(target)) return;
  await fsp.mkdir(path.dirname(target), { recursive: true });
  const partial = `${target}.part`;

  for (let attempt = 1; ; attempt++) {
    const have = fs.existsSync(partial) ? (await fsp.stat(partial)).size : 0;
    try {
      const response = await fetch(url, { headers: have > 0 ? { Range: `bytes=${have}-` } : {} });
      if (response.status === 416) { await fsp.rm(partial, { force: true }); throw new Error('The partial download no longer matches.'); }
      if (!response.ok) throw Object.assign(new Error(`Download failed (${response.status}).`), { fatal: response.status < 500 && response.status !== 429 });
      const resumed = response.status === 206;
      const total = Number(response.headers.get('content-length') || 0) + (resumed ? have : 0);
      let received = resumed ? have : 0;
      const counted = Readable.fromWeb(response.body).on('data', (chunk) => { received += chunk.length; onProgress(received, total); });
      await pipeline(counted, fs.createWriteStream(partial, { flags: resumed ? 'a' : 'w' }));
      if (total > 0 && received !== total) throw new Error('The connection was interrupted.');
      await fsp.rename(partial, target);
      return;
    } catch (error) {
      if (error.fatal || attempt >= 5) throw error;
      await new Promise((resolve) => setTimeout(resolve, 1000 * 2 ** attempt));
    }
  }
}
