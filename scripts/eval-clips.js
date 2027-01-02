// Test speech for scripts/eval-voice.js, made on this computer by free Piper voices (downloaded once from GitHub).
import fs from 'node:fs/promises';
import { existsSync } from 'node:fs';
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

async function speech(text, speaker, speed) {
  const name = `${speaker.model}-${speaker.sid ?? 0}-${speaker.pitch ?? 1}-${speed}-${Buffer.from(text).toString('hex').slice(0, 120)}.f32`;
  const file = path.join(CACHE, 'clips', name);
  try {
    const raw = await fs.readFile(file);
    return new Float32Array(raw.buffer.slice(raw.byteOffset, raw.byteOffset + raw.length));
  } catch { /* not made yet */ }
  const tts = await voice(speaker.model);
  const made = tts.generate({ text, sid: speaker.sid ?? 0, speed, enableExternalBuffer: false });
  const pcm = resample(made.samples, (made.sampleRate / 16000) * (speaker.pitch ?? 1));
  await fs.mkdir(path.dirname(file), { recursive: true });
  await fs.writeFile(file, Buffer.from(pcm.buffer));
  return pcm;
}

/**
 * Every phrase by every speaker, normal and fast, in a quiet room and next to a loud laptop fan.
 * A phrase is a text, or { text, say, as } when another language's voice says it with an accent.
 */
export async function makeClips(groups, { speeds = [1, 1.25], fans = [0.002, 0.03] } = {}) {
  const clips = [];
  let seed = 1;
  for (const [lang, phrases] of Object.entries(groups)) {
    for (const phrase of phrases) {
      const { text, say = text, as = lang } = typeof phrase === 'string' ? { text: phrase } : phrase;
      for (const speaker of SPEAKERS[as]) for (const speed of speeds) {
        const spoken = await speech(say, speaker, speed);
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
          clips.push({ lang, text, pcm, who: `${speaker.model.slice(0, 11)}${speaker.sid ?? ''}x${speaker.pitch ?? 1}`, speed, fan });
        }
      }
    }
  }
  return clips;
}
