import fs from 'node:fs/promises';
import path from 'node:path';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { MsEdgeTTS, OUTPUT_FORMAT } from 'msedge-tts';
import { LocalSpeechEngine } from '../src/speech-engine.js';
import { decodeWavToFloat32 } from '../src/audio-utils.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');
const OUT = path.join(ROOT, 'data', 'eval');

const PHRASES = [
  { lang: 'en', voice: 'en-US-JennyNeural', text: 'Open Chrome' },
  { lang: 'en', voice: 'en-US-JennyNeural', text: 'Open Notepad' },
  { lang: 'en', voice: 'en-US-JennyNeural', text: 'Close tab' },
  { lang: 'en', voice: 'en-US-JennyNeural', text: 'Scroll down' },
  { lang: 'en', voice: 'en-US-JennyNeural', text: 'What time is it' },
  { lang: 'en', voice: 'en-US-JennyNeural', text: 'Search for recipes' },
  { lang: 'en', voice: 'en-US-GuyNeural', text: 'Open calculator' },
  { lang: 'en', voice: 'en-US-GuyNeural', text: 'Take a screenshot' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Odpri Chrome' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Odpri beležnico' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Zapri zavihek' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Pomakni dol' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Koliko je ura' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Poišči recepte' },
  { lang: 'sl', voice: 'sl-SI-RokNeural', text: 'Odpri kalkulator' },
  { lang: 'sl', voice: 'sl-SI-RokNeural', text: 'Naredi posnetek zaslona' },
  { lang: 'sl', voice: 'sl-SI-RokNeural', text: 'Zbudi se' },
  { lang: 'sl', voice: 'sl-SI-PetraNeural', text: 'Pokaži številke' }
];

const MODES = [
  { name: 'auto-en-only', language: 'auto', autoLanguages: ['en'] },
  { name: 'auto-en-sl', language: 'auto', autoLanguages: ['en', 'sl'] },
  { name: 'forced-sl', language: 'sl', autoLanguages: ['en', 'sl'] },
  { name: 'forced-en', language: 'en', autoLanguages: ['en', 'sl'] }
];

function run(cmd, args) {
  return new Promise((resolve, reject) => {
    const p = spawn(cmd, args, { stdio: ['ignore', 'pipe', 'pipe'] });
    let err = '';
    p.stderr.on('data', (d) => { err += d; });
    p.on('close', (code) => code === 0 ? resolve() : reject(new Error(err || `${cmd} exited ${code}`)));
  });
}

async function synth(phrase, wavPath) {
  const dir = path.dirname(wavPath);
  await fs.mkdir(dir, { recursive: true });
  const mp3Path = wavPath.replace(/\.wav$/i, '.mp3');
  const edge = new MsEdgeTTS({ connectionTimeoutMs: 8000, synthesisTimeoutMs: 15000 });
  await edge.setMetadata(phrase.voice, OUTPUT_FORMAT.AUDIO_24KHZ_96KBITRATE_MONO_MP3);
  const { audioFilePath } = await edge.toFile(dir, phrase.text, { rate: '+0%' });
  edge.close();
  await fs.rename(audioFilePath, mp3Path).catch(async () => {
    await fs.copyFile(audioFilePath, mp3Path);
  });
  await run('ffmpeg', ['-y', '-i', mp3Path, '-ac', '1', '-ar', '16000', wavPath]);
}

function norm(s) {
  return (s || '').toLowerCase().normalize('NFD').replace(/\p{M}/gu, '').replace(/[^a-z0-9\s]/g, ' ').replace(/\s+/g, ' ').trim();
}

function hit(expected, got) {
  const e = norm(expected);
  const g = norm(got);
  if (!g) return false;
  if (g.includes(e) || e.includes(g)) return true;
  const ew = new Set(e.split(' '));
  const gw = g.split(' ');
  const overlap = gw.filter((w) => ew.has(w)).length;
  return overlap >= Math.max(1, Math.ceil(ew.size * 0.6));
}

async function main() {
  await fs.mkdir(OUT, { recursive: true });
  const speech = new LocalSpeechEngine(null);
  speech.on('status', (st) => {
    if (st.detail) process.stdout.write(`  ${st.detail}\n`);
  });

  const modelId = process.argv[2] || 'whisper-base';
  console.log(`Loading ${modelId}...`);
  await speech.ensureModel(modelId, false);

  const clips = [];
  for (const phrase of PHRASES) {
    const slug = `${phrase.lang}_${phrase.voice.split('-').pop()}_${norm(phrase.text).replace(/\s+/g, '_')}`;
    const wavPath = path.join(OUT, `${slug}.wav`);
    try {
      await fs.access(wavPath);
    } catch {
      process.stdout.write(`synth ${phrase.lang}: ${phrase.text}\n`);
      await synth(phrase, wavPath);
    }
    const buf = await fs.readFile(wavPath);
    clips.push({ phrase, pcm: decodeWavToFloat32(buf, 16000) });
  }

  const summary = [];
  for (const mode of MODES) {
    let ok = 0;
    let slOk = 0;
    let slN = 0;
    let enOk = 0;
    let enN = 0;
    let ms = 0;
    console.log(`\n=== ${mode.name} / ${modelId} ===`);
    for (const clip of clips) {
      const t0 = Date.now();
      const res = await speech.transcribePcm16k(clip.pcm, {
        modelId,
        language: mode.language,
        autoLanguages: mode.autoLanguages,
        ecoMode: false,
        promptMode: 'lang'
      });
      const latency = Date.now() - t0;
      ms += latency;
      const matched = hit(clip.phrase.text, res.text);
      if (matched) ok++;
      if (clip.phrase.lang === 'sl') { slN++; if (matched) slOk++; }
      else { enN++; if (matched) enOk++; }
      console.log(`${matched ? 'OK ' : 'MISS'} [${clip.phrase.lang}->${res.detectedLanguage}] "${clip.phrase.text}" => "${res.text}" (${latency} ms)`);
    }
    summary.push({
      mode: mode.name,
      modelId,
      ok,
      total: clips.length,
      en: `${enOk}/${enN}`,
      sl: `${slOk}/${slN}`,
      avgMs: Math.round(ms / clips.length)
    });
  }

  console.log('\nSUMMARY');
  for (const row of summary) {
    console.log(`${row.mode}: ${row.ok}/${row.total}  EN ${row.en}  SL ${row.sl}  avg ${row.avgMs} ms`);
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
