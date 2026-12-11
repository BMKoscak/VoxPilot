import path from 'node:path';
import fs from 'node:fs/promises';
import readline from 'node:readline';
import { fileURLToPath } from 'node:url';
import { env } from '@huggingface/transformers';
import { KokoroTTS } from 'kokoro-js';
import { MsEdgeTTS, OUTPUT_FORMAT } from 'msedge-tts';
import { LocalSpeechEngine } from './speech-engine.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');
const MODELS_DIR = path.join(PROJECT_ROOT, 'models');
const EDGE_TTS_CACHE_DIR = path.join(PROJECT_ROOT, 'data', 'multilingual_tts');

env.cacheDir = MODELS_DIR;
env.allowLocalModels = true;
env.allowRemoteModels = true;

const KOKORO_MODEL_ID = 'onnx-community/Kokoro-82M-v1.0-ONNX';

// Native Lifelike Human Neural Voices across 25+ languages (matched by female / male persona!)
const MULTILINGUAL_HUMAN_VOICES = {
  sl: { female: 'sl-SI-PetraNeural', male: 'sl-SI-RokNeural' },
  de: { female: 'de-DE-SeraphinaMultilingualNeural', male: 'de-DE-FlorianMultilingualNeural' },
  es: { female: 'es-ES-XimenaMultilingualNeural', male: 'es-ES-AlvaroNeural' },
  fr: { female: 'fr-FR-VivienneMultilingualNeural', male: 'fr-FR-RemyMultilingualNeural' },
  it: { female: 'it-IT-ElsaNeural', male: 'it-IT-GiuseppeMultilingualNeural' },
  pt: { female: 'pt-PT-RaquelNeural', male: 'pt-PT-DuarteNeural' },
  nl: { female: 'nl-NL-FennaNeural', male: 'nl-NL-MaartenNeural' },
  pl: { female: 'pl-PL-ZofiaNeural', male: 'pl-PL-MarekNeural' },
  cs: { female: 'cs-CZ-VlastaNeural', male: 'cs-CZ-AntoninNeural' },
  sk: { female: 'sk-SK-ViktoriaNeural', male: 'sk-SK-LukasNeural' },
  hr: { female: 'hr-HR-GabrijelaNeural', male: 'hr-HR-SreckoNeural' },
  sr: { female: 'sr-RS-SophieNeural', male: 'sr-RS-NicholasNeural' },
  bs: { female: 'bs-BA-VesnaNeural', male: 'bs-BA-GoranNeural' },
  ru: { female: 'ru-RU-SvetlanaNeural', male: 'ru-RU-DmitryNeural' },
  uk: { female: 'uk-UA-PolinaNeural', male: 'uk-UA-OstapNeural' },
  tr: { female: 'tr-TR-EmelNeural', male: 'tr-TR-AhmetNeural' },
  ar: { female: 'ar-SA-ZariyahNeural', male: 'ar-SA-HamedNeural' },
  hi: { female: 'hi-IN-SwaraNeural', male: 'hi-IN-MadhurNeural' },
  zh: { female: 'zh-CN-XiaoxiaoNeural', male: 'zh-CN-YunxiNeural' },
  ja: { female: 'ja-JP-NanamiNeural', male: 'ja-JP-KeitaNeural' },
  ko: { female: 'ko-KR-SunHiNeural', male: 'ko-KR-InJoonNeural' },
  sv: { female: 'sv-SE-SofieNeural', male: 'sv-SE-MattiasNeural' },
  ro: { female: 'ro-RO-AlinaNeural', male: 'ro-RO-EmilNeural' },
  hu: { female: 'hu-HU-NoemiNeural', male: 'hu-HU-TamasNeural' },
  el: { female: 'el-GR-AthinaNeural', male: 'el-GR-NestorasNeural' }
};

const speech = new LocalSpeechEngine(null);
let kokoroInstance = null;
let kokoroLoadingPromise = null;
const phraseAudioCache = new Map();

function emit(obj) {
  process.stdout.write(JSON.stringify(obj) + '\n');
}

speech.on('status', (st) => {
  emit({ event: 'model_status', ...st });
});

async function ensureKokoroLoaded() {
  if (kokoroInstance) return kokoroInstance;
  if (kokoroLoadingPromise) return kokoroLoadingPromise;

  kokoroLoadingPromise = (async () => {
    try {
      emit({
        event: 'tts_status',
        status: 'loading',
        detail: 'Warming up Kokoro-82M human voice engine...'
      });

      const tts = await KokoroTTS.from_pretrained(KOKORO_MODEL_ID, {
        dtype: 'q8',
        device: 'cpu'
      });

      kokoroInstance = tts;
      emit({ event: 'tts_status', status: 'ready', progress: 100 });
      return tts;
    } finally {
      kokoroLoadingPromise = null;
    }
  })();

  return kokoroLoadingPromise;
}

function float32ToPcm16Base64(float32) {
  const pcm16 = Buffer.alloc(float32.length * 2);
  for (let i = 0; i < float32.length; i++) {
    const s = Math.max(-1, Math.min(1, float32[i]));
    pcm16.writeInt16LE(s < 0 ? Math.round(s * 0x8000) : Math.round(s * 0x7fff), i * 2);
  }
  return pcm16.toString('base64');
}

async function generateKokoroPcmBase64(text, voiceId = 'af_heart', speed = 1.0) {
  const cleanText = (text || '').trim();
  if (!cleanText) return { kind: 'pcm24k', sampleRate: 24000, pcmBase64: '' };

  const safeSpeed = Math.max(0.65, Math.min(1.6, Number(speed || 1.0)));
  const cacheKey = `kokoro|${voiceId}|${safeSpeed.toFixed(2)}|${cleanText}`;
  if (phraseAudioCache.has(cacheKey)) {
    return phraseAudioCache.get(cacheKey);
  }

  const tts = await ensureKokoroLoaded();
  const validVoice = tts.voices && tts.voices[voiceId] ? voiceId : 'af_heart';
  const out = await tts.generate(cleanText, { voice: validVoice, speed: safeSpeed });

  const result = {
    kind: 'pcm24k',
    sampleRate: out.sampling_rate || 24000,
    pcmBase64: float32ToPcm16Base64(out.audio)
  };

  if (cleanText.length <= 72) {
    if (phraseAudioCache.size > 100) {
      phraseAudioCache.delete(phraseAudioCache.keys().next().value);
    }
    phraseAudioCache.set(cacheKey, result);
  }
  return result;
}

async function generateMultilingualHumanAudio(text, langCode, voiceId = 'af_heart', speed = 1.0) {
  const cleanLang = (langCode || 'en').split('-')[0].toLowerCase();
  if (cleanLang === 'en' || cleanLang === 'auto' || !MULTILINGUAL_HUMAN_VOICES[cleanLang]) {
    return generateKokoroPcmBase64(text, voiceId, speed);
  }

  const isMale = voiceId.startsWith('am_') || voiceId.startsWith('bm_');
  const neuralVoice = isMale
    ? MULTILINGUAL_HUMAN_VOICES[cleanLang].male
    : MULTILINGUAL_HUMAN_VOICES[cleanLang].female;

  try {
    const subDir = path.join(EDGE_TTS_CACHE_DIR, `${Date.now()}_${Math.random().toString(36).slice(2, 6)}`);
    await fs.mkdir(subDir, { recursive: true });

    const edge = new MsEdgeTTS({ connectionTimeoutMs: 6000, synthesisTimeoutMs: 12000 });
    await edge.setMetadata(neuralVoice, OUTPUT_FORMAT.AUDIO_24KHZ_96KBITRATE_MONO_MP3);
    const ratePct = `${Math.round(((Number(speed || 1.0)) - 1.0) * 100)}%`;
    const { audioFilePath } = await edge.toFile(subDir, text, {
      rate: ratePct.startsWith('-') ? ratePct : `+${ratePct}`
    });
    edge.close();

    return {
      kind: 'mp3_file',
      mp3Path: audioFilePath,
      voiceUsed: neuralVoice
    };
  } catch {
    // Offline fallback to local Kokoro-82M
    return generateKokoroPcmBase64(text, voiceId, speed);
  }
}

const rl = readline.createInterface({
  input: process.stdin,
  crlfDelay: Infinity
});

emit({ event: 'ready', pid: process.pid, root: PROJECT_ROOT });

rl.on('line', async (line) => {
  const trimmed = line.trim();
  if (!trimmed) return;

  let msg;
  try {
    msg = JSON.parse(trimmed);
  } catch {
    return;
  }

  const id = msg.id || '';
  try {
    if (msg.cmd === 'load_model') {
      await speech.ensureModel(msg.modelId || 'whisper-tiny', msg.ecoMode !== false);
      if (msg.warmupKokoro !== false) {
        ensureKokoroLoaded()
          .then(() => generateKokoroPcmBase64("I'm here.", msg.voiceId || 'af_heart', 1.03))
          .catch(() => {});
      }
      emit({ id, ok: true, models: speech.getCatalogWithStatus() });
      return;
    }

    if (msg.cmd === 'load_kokoro') {
      await ensureKokoroLoaded();
      emit({ id, ok: true });
      return;
    }

    if (msg.cmd === 'transcribe_b64') {
      const buf = Buffer.from(msg.pcmBase64 || '', 'base64');
      const sampleCount = Math.floor(buf.length / 2);
      const float32 = new Float32Array(sampleCount);
      for (let i = 0; i < sampleCount; i++) {
        float32[i] = buf.readInt16LE(i * 2) / 32768.0;
      }

      const res = await speech.transcribePcm16k(float32, {
        modelId: msg.modelId || 'whisper-tiny',
        language: msg.language || 'auto',
        translateToEnglish: Boolean(msg.translateToEnglish),
        ecoMode: msg.ecoMode !== false,
        autoLanguages: Array.isArray(msg.autoLanguages) ? msg.autoLanguages : [],
        fallbackLanguage: msg.fallbackLanguage || 'en'
      });

      emit({ id, ok: true, ...res });
      return;
    }

    if (msg.cmd === 'score_candidates') {
      const res = await speech.scoreCandidates(Array.isArray(msg.phrases) ? msg.phrases : [], { top: msg.top || 5 });
      emit({ id, ...res });
      return;
    }

    if (msg.cmd === 'human_tts' || msg.cmd === 'kokoro_tts' || msg.cmd === 'neural_tts') {
      const generated = await generateMultilingualHumanAudio(
        msg.text || 'Ready.',
        msg.language || 'en',
        msg.voiceId || 'af_heart',
        msg.speed || 1.0
      );
      emit({ id, ok: true, ...generated });
      return;
    }

    emit({ id, ok: false, error: `Unknown worker cmd: ${msg.cmd}` });
  } catch (err) {
    emit({ id, ok: false, error: err.message || String(err) });
  }
});
