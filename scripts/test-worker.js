import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import path from 'node:path';
import { spawn } from 'node:child_process';
import readline from 'node:readline';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT = path.resolve(__dirname, '..');

async function main() {
  const worker = spawn('node', [path.join(ROOT, 'src', 'whisper-worker.js')], {
    cwd: ROOT,
    stdio: ['pipe', 'pipe', 'inherit']
  });

  const rl = readline.createInterface({ input: worker.stdout });
  const pending = new Map();

  rl.on('line', (line) => {
    if (!line.trim().startsWith('{')) return;
    const msg = JSON.parse(line);
    if (msg.id && pending.has(msg.id)) {
      pending.get(msg.id)(msg);
      pending.delete(msg.id);
    }
  });

  const call = (id, payload) => new Promise((resolve) => {
    pending.set(id, resolve);
    worker.stdin.write(JSON.stringify({ id, ...payload }) + '\n');
  });

  // 1. Test Kokoro-82M 24kHz real human English voice
  const ttsEn = await call('tts_en', {
    cmd: 'human_tts',
    text: 'Open Calculator',
    language: 'en',
    voiceId: 'af_heart',
    speed: 1.03
  });
  assert.equal(ttsEn.ok, true, `English human TTS failed: ${ttsEn.error}`);
  assert.equal(ttsEn.kind, 'pcm24k');
  const humanPcm24k = Buffer.from(ttsEn.pcmBase64, 'base64');
  console.log(`1. Kokoro-82M Human Voice (EN) OK: ${humanPcm24k.length} bytes @ ${ttsEn.sampleRate} Hz`);

  // 2. Test Whisper single-pass transcription + exact <|lang|> auto-detection
  const samples24k = humanPcm24k.length / 2;
  const samples16k = Math.floor((samples24k * 16000) / 24000);
  const pcm16k = Buffer.alloc(samples16k * 2);
  for (let i = 0; i < samples16k; i++) {
    const srcIdx = Math.min(samples24k - 1, Math.floor((i * 24000) / 16000));
    pcm16k.writeInt16LE(humanPcm24k.readInt16LE(srcIdx * 2), i * 2);
  }

  const sttRes = await call('stt_auto', {
    cmd: 'transcribe_b64',
    pcmBase64: pcm16k.toString('base64'),
    modelId: 'whisper-tiny',
    language: 'auto',
    ecoMode: true
  });
  assert.equal(sttRes.ok, true, `Whisper failed: ${sttRes.error}`);
  assert.equal(sttRes.detectedLanguage, 'en', `Expected detectedLanguage='en', got '${sttRes.detectedLanguage}'`);
  console.log(`2. Whisper Auto-Language Detection OK: "${sttRes.text}" [detectedLanguage=${sttRes.detectedLanguage}] (${sttRes.latencyMs} ms)`);

  // 3. Test Multilingual Natural Human Neural Voice (Slovenian!)
  const ttsSl = await call('tts_sl', {
    cmd: 'human_tts',
    text: 'Tukaj sem, poslušam.',
    language: 'sl',
    voiceId: 'af_heart',
    speed: 1.0
  });
  assert.equal(ttsSl.ok, true, `Multilingual human TTS failed: ${ttsSl.error}`);
  if (ttsSl.kind === 'mp3_file') {
    const stat = await fs.stat(ttsSl.mp3Path);
    assert.ok(stat.size > 1000, 'Expected non-empty Slovenian neural MP3');
    console.log(`3. Multilingual Human Voice (SL - ${ttsSl.voiceUsed}) OK: ${stat.size} bytes`);
    await fs.rm(path.dirname(ttsSl.mp3Path), { recursive: true, force: true });
  } else {
    console.log('3. Multilingual offline Kokoro fallback OK');
  }

  worker.kill();
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
