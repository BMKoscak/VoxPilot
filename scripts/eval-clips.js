// Test speech for scripts/eval-voice.js, made on this computer by free Piper voices (downloaded once from GitHub).
import fs from 'node:fs/promises';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const CACHE = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'data', 'eval');
const VOICES_DIR = process.env.VOXPILOT_EVAL_VOICES_DIR || path.join(CACHE, 'voices');
const RELEASE = 'https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models';

/** pitch: resampling factor, so one Slovenian voice can stand in for several speakers. */
export const SPEAKERS = {
  en: [
    { model: 'en_US-ryan-medium' }, { model: 'en_GB-alba-medium' },
    { model: 'en_US-libritts_r-medium', sid: 12 }, { model: 'en_US-libritts_r-medium', sid: 77 },
    { model: 'en_US-libritts_r-medium', sid: 205 }, { model: 'en_US-libritts_r-medium', sid: 431 },
  ],
  sl: [
    { model: 'sl_SI-artur-medium' }, { model: 'sl_SI-artur-medium', pitch: 1.12 }, { model: 'sl_SI-artur-medium', pitch: 1.25 },
    { model: 'sl_SI-artur-medium', pitch: 0.92 },
  ],
};

const loaded = new Map();
async function voice(model) {
  if (loaded.has(model)) return loaded.get(model);
  const name = `vits-piper-${model}`;
  const folder = path.join(VOICES_DIR, name);
  if (!existsSync(folder)) {
    await fs.mkdir(VOICES_DIR, { recursive: true });
    const response = await fetch(`${RELEASE}/${name}.tar.bz2`);
    if (!response.ok) throw new Error(`${name}: HTTP ${response.status}`);
    await fs.writeFile(path.join(VOICES_DIR, `${name}.tar.bz2`), Buffer.from(await response.arrayBuffer()));
    execFileSync('tar', ['-xjf', `${name}.tar.bz2`], { cwd: VOICES_DIR });
  }
  const sherpa = createRequire(import.meta.url)('sherpa-onnx-node');
  const tts = new sherpa.OfflineTts({
    model: {
      vits: { model: path.join(folder, `${model}.onnx`), tokens: path.join(folder, 'tokens.txt'), dataDir: path.join(folder, 'espeak-ng-data') },
      numThreads: 2, provider: 'cpu',
    },
  });
  loaded.set(model, tts);
  return tts;
}

function resample(source, step) {
  const out = new Float32Array(Math.floor(source.length / step));
  for (let i = 0; i < out.length; i++) {
    const at = i * step, low = Math.floor(at), high = Math.min(source.length - 1, low + 1);
    out[i] = source[low] + (source[high] - source[low]) * (at - low);
  }
  return out;
}

/** Seeded, so every run measures the same audio. */
function random(seed) {
  let a = seed >>> 0;
  return () => { a = (a + 0x6D2B79F5) >>> 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t; return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}

const cacheFile = ({ text, speaker, speed }) => path.join(CACHE, 'clips',
  `${speaker.model}-${speaker.sid ?? 0}-${speaker.pitch ?? 1}-${speed}-${Buffer.from(text).toString('hex').slice(0, 120)}.f32`);

async function speak(line) {
  const tts = await voice(line.speaker.model);
  const made = tts.generate({ text: line.text, sid: line.speaker.sid ?? 0, speed: line.speed, enableExternalBuffer: false });
  const pcm = resample(made.samples, (made.sampleRate / 16000) * (line.speaker.pitch ?? 1));
  await fs.writeFile(cacheFile(line), Buffer.from(pcm.buffer));
}

/** Made in a process of its own: on Windows the voices and the recognisers need different onnxruntime.dll files. */
async function speakMissing(lines) {
  const missing = lines.filter((line) => !existsSync(cacheFile(line)));
  if (!missing.length) return;
  await fs.mkdir(path.join(CACHE, 'clips'), { recursive: true });
  execFileSync(process.execPath, [fileURLToPath(import.meta.url), '--speak'], { input: JSON.stringify(missing), stdio: ['pipe', 'inherit', 'ignore'] });
}

async function speech(line) {
  const raw = await fs.readFile(cacheFile(line));
  return new Float32Array(raw.buffer.slice(raw.byteOffset, raw.byteOffset + raw.length));
}

/**
 * Every phrase by every speaker, normal and fast, in a quiet room and next to a loud laptop fan.
 * A phrase is a text, or { text, say, as } when another language's voice says it with an accent.
 */
export async function makeClips(groups, { speeds = [1, 1.25], fans = [0.002, 0.03] } = {}) {
  const lines = Object.entries(groups).flatMap(([lang, phrases]) => phrases.flatMap((phrase) => {
    const { text, say = text, as = lang } = typeof phrase === 'string' ? { text: phrase } : phrase;
    return SPEAKERS[as].flatMap((speaker) => speeds.map((speed) => ({ lang, name: text, text: say, speaker, speed })));
  }));
  await speakMissing(lines);

  const clips = [];
  let seed = 1;
  for (const line of lines) {
    const spoken = await speech(line);
    for (const fan of fans) {
      const noise = random(seed++);
      const pcm = new Float32Array(spoken.length + 16000); // half a second of room before and after
      let peak = 0;
      for (const v of spoken) peak = Math.max(peak, Math.abs(v));
      let hum = 0;
      for (let i = 0; i < pcm.length; i++) {
        hum = 0.9 * hum + (noise() - 0.5) * fan;
        pcm[i] = hum + (((spoken[i - 8000] ?? 0) / peak) * 0.35);
      }
      const { model, sid = '', pitch = 1 } = line.speaker;
      clips.push({ lang: line.lang, text: line.name, pcm, who: `${model.slice(0, 11)}${sid}x${pitch}`, speed: line.speed, fan });
    }
  }
  return clips;
}

if (process.argv[2] === '--speak' && process.argv[1] === fileURLToPath(import.meta.url))
  for (const line of JSON.parse(readFileSync(0, 'utf8'))) await speak(line);
