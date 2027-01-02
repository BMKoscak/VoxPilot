import readline from 'node:readline';
import { Whisper, WHISPER_MODELS } from './whisper.js';
import { Parakeet } from './parakeet.js';
import { WakeDetector } from './wake.js';
import { preprocessPcm16k } from './audio.js';
import { speakOffline, speakOnline, unloadVoice } from './voices.js';

/**
 * The speech process. Reads one JSON request per line from stdin, writes one JSON answer per line to stdout.
 * Recognition requests run one after another; speaking runs next to them.
 */
/** Checks wake phrases the detector was not trained for, such as a name the user made up. */
const WAKE_MODEL = 'whisper-tiny';

const SHORT_PHRASE = 16000 * 4;

const emit = (message) => process.stdout.write(`${JSON.stringify(message)}\n`);

/** One loaded model that can be swapped. */
class Slot {
  current = null;

  async get(modelId, threads, quiet = false) {
    if (this.current?.modelId === modelId && this.current.threads === threads) return this.current.model;
    await this.clear();
    const status = (phase, percent = 0) => { if (!quiet || phase === 'downloading') emit({ event: 'model_status', modelId, phase, percent }); };
    try {
      const model = modelId === 'parakeet-v3' ? await Parakeet.load(threads, status) : await Whisper.load(modelId, threads, status);
      this.current = { modelId, threads, model };
      status('ready', 100);
      return model;
    } catch (error) {
      emit({ event: 'model_status', modelId, phase: 'failed', percent: 0, detail: error.message });
      throw error;
    }
  }

  async clear() {
    const old = this.current;
    this.current = null;
    await old?.model.dispose();
  }
}

const recogniser = new Slot();
const wake = new Slot();
/** Whisper for short phrases while Parakeet is the chosen model. */
const shortPhrases = new Slot();
let detector = null;
let lastWhisper = null;

function decodePcm(base64) {
  const bytes = Buffer.from(base64 || '', 'base64');
  const samples = new Float32Array(Math.floor(bytes.length / 2));
  for (let i = 0; i < samples.length; i++) samples[i] = bytes.readInt16LE(i * 2) / 32768;
  return samples;
}

/** The trained phrases cost almost nothing to check. Whisper is only loaded for the user's own phrases. */
async function checkWake(audio, phrases, strict, threads) {
  const startedAt = Date.now();
  detector ??= WakeDetector.load().catch((error) => { detector = null; throw error; });
  const trained = await detector;
  const known = new Set(trained.known(phrases.map((p) => p.text)).map((k) => k.phrase));
  const result = await trained.check(audio, [...known], strict);
  const own = phrases.filter((p) => !known.has(p.text));
  if (!result.heard && own.length) return (await wakeModel(threads)).checkWake(audio, own);
  return { ...result, latencyMs: Date.now() - startedAt };
}

/** The small wake model, or the main one when that already is the small one. */
function wakeModel(threads) {
  return recogniser.current?.modelId === WAKE_MODEL ? recogniser.current.model : wake.get(WAKE_MODEL, threads, true);
}

const threadsOf = (m) => Math.max(1, Number(m.threads) || 2);

const recognition = {
  async load_model(m) {
    lastWhisper = null;
    if (m.modelId !== 'parakeet-v3') await shortPhrases.clear();
    await recogniser.get(m.modelId, threadsOf(m));
    return {};
  },
  async unload_model() {
    await recogniser.clear();
    await shortPhrases.clear();
    lastWhisper = null;
    await unloadVoice();
    return {};
  },
  async wake_check(m) {
    return checkWake(decodePcm(m.pcmBase64), m.phrases || [], Boolean(m.strict), threadsOf(m));
  },
  async transcribe(m) {
    const audio = decodePcm(m.pcmBase64);
    const languages = m.language && m.language !== 'auto' ? [m.language, 'en'] : m.autoLanguages || [];
    let model = await recogniser.get(m.modelId, threadsOf(m));
    // Parakeet is excellent at sentences, but in two or three Slovenian words it drifts into related languages.
    if (model instanceof Parakeet && languages.includes('sl') && audio.length < SHORT_PHRASE) model = await shortPhrases.get('whisper-base', threadsOf(m), true);
    lastWhisper = model instanceof Whisper ? model : null;
    if (model instanceof Whisper) return model.transcribe(audio, m);
    const startedAt = Date.now();
    const cleaned = preprocessPcm16k(audio, 16000);
    const text = cleaned.pcm.length < 2400 ? '' : await model.transcribe(cleaned.pcm, languages);
    return { text, rawText: text, skipped: text === '', durationSec: cleaned.durationSec, latencyMs: Date.now() - startedAt };
  },
  async score_candidates(m) {
    return lastWhisper ? lastWhisper.scoreCandidates(m.phrases || [], { top: m.top || 5 }) : { ok: false };
  },
};

const speaking = {
  tts: (m) => speakOffline(m.text, m.voiceId, m.speed),
  tts_online: async (m) => ({ mp3Path: await speakOnline(m.text, m.language, Boolean(m.male), m.speed, m.folder) }),
};

let queue = Promise.resolve();

async function answer(message, handler) {
  try { emit({ ok: true, ...(await handler(message)), id: message.id }); }
  catch (error) { emit({ id: message.id, ok: false, error: error?.message || String(error) }); }
}

const input = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
input.on('line', (line) => {
  let message;
  try { message = JSON.parse(line); } catch { return; }
  if (Object.hasOwn(recognition, message.cmd)) queue = queue.then(() => answer(message, recognition[message.cmd]));
  else if (Object.hasOwn(speaking, message.cmd)) void answer(message, speaking[message.cmd]);
  else emit({ id: message.id, ok: false, error: `Unknown request "${message.cmd}".` });
});
// VoxPilot closed or crashed: do not stay behind as an orphan.
input.on('close', () => process.exit(0));

emit({ event: 'ready', models: [...Object.keys(WHISPER_MODELS), 'parakeet-v3'] });
