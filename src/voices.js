import fs from 'node:fs/promises';
import './paths.js';
import { whenUnlocked } from './session.js';

const KOKORO = 'onnx-community/Kokoro-82M-v1.0-ONNX';

const ONLINE_VOICES = {
  sl: ['sl-SI-PetraNeural', 'sl-SI-RokNeural'],
  de: ['de-DE-SeraphinaMultilingualNeural', 'de-DE-FlorianMultilingualNeural'],
  es: ['es-ES-XimenaNeural', 'es-ES-AlvaroNeural'],
  fr: ['fr-FR-VivienneMultilingualNeural', 'fr-FR-RemyMultilingualNeural'],
  it: ['it-IT-ElsaNeural', 'it-IT-GiuseppeMultilingualNeural'],
  pt: ['pt-PT-RaquelNeural', 'pt-PT-DuarteNeural'],
  nl: ['nl-NL-FennaNeural', 'nl-NL-MaartenNeural'],
  pl: ['pl-PL-ZofiaNeural', 'pl-PL-MarekNeural'],
  cs: ['cs-CZ-VlastaNeural', 'cs-CZ-AntoninNeural'],
  sk: ['sk-SK-ViktoriaNeural', 'sk-SK-LukasNeural'],
  hr: ['hr-HR-GabrijelaNeural', 'hr-HR-SreckoNeural'],
  sr: ['sr-RS-SophieNeural', 'sr-RS-NicholasNeural'],
  bs: ['bs-BA-VesnaNeural', 'bs-BA-GoranNeural'],
  ru: ['ru-RU-SvetlanaNeural', 'ru-RU-DmitryNeural'],
  uk: ['uk-UA-PolinaNeural', 'uk-UA-OstapNeural'],
  tr: ['tr-TR-EmelNeural', 'tr-TR-AhmetNeural'],
  ar: ['ar-SA-ZariyahNeural', 'ar-SA-HamedNeural'],
  hi: ['hi-IN-SwaraNeural', 'hi-IN-MadhurNeural'],
  zh: ['zh-CN-XiaoxiaoNeural', 'zh-CN-YunxiNeural'],
  ja: ['ja-JP-NanamiNeural', 'ja-JP-KeitaNeural'],
  ko: ['ko-KR-SunHiNeural', 'ko-KR-InJoonNeural'],
  sv: ['sv-SE-SofieNeural', 'sv-SE-MattiasNeural'],
  ro: ['ro-RO-AlinaNeural', 'ro-RO-EmilNeural'],
  hu: ['hu-HU-NoemiNeural', 'hu-HU-TamasNeural'],
  el: ['el-GR-AthinaNeural', 'el-GR-NestorasNeural'],
};

let kokoro = null;
const recent = new Map();

/** English speech from Kokoro-82M, on this computer. The model is only loaded when something is said. */
export async function speakOffline(text, voiceId, speed) {
  const clean = String(text || '').trim();
  if (!clean) return { sampleRate: 24000, pcmBase64: '' };
  const pace = Math.max(0.65, Math.min(1.6, Number(speed) || 1));
  const key = `${voiceId}|${pace.toFixed(2)}|${clean}`;
  if (recent.has(key)) return recent.get(key);

  kokoro ??= import('kokoro-js')
    .then(({ KokoroTTS }) => whenUnlocked(() => KokoroTTS.from_pretrained(KOKORO, { dtype: 'q8', device: 'cpu' })))
    .catch((error) => { kokoro = null; throw error; });
  const tts = await kokoro;
  const audio = await tts.generate(clean, { voice: tts.voices?.[voiceId] ? voiceId : 'af_heart', speed: pace });

  const pcm = Buffer.alloc(audio.audio.length * 2);
  audio.audio.forEach((v, i) => pcm.writeInt16LE(Math.round(Math.max(-1, Math.min(1, v)) * 32767), i * 2));
  const result = { sampleRate: audio.sampling_rate || 24000, pcmBase64: pcm.toString('base64') };
  if (clean.length <= 72) {
    if (recent.size >= 60) recent.delete(recent.keys().next().value);
    recent.set(key, result);
  }
  return result;
}

export async function unloadVoice() {
  const loaded = kokoro;
  kokoro = null;
  recent.clear();
  await (await loaded?.catch(() => null))?.model?.dispose?.();
}

/** Microsoft's online voices. Sends `text` over the internet; the app only calls this after the user allowed it. */
export async function speakOnline(text, language, male, speed, folder) {
  const voices = ONLINE_VOICES[String(language).split('-')[0].toLowerCase()];
  if (!voices) throw new Error(`There is no online voice for "${language}".`);
  const { MsEdgeTTS, OUTPUT_FORMAT } = await import('msedge-tts');
  await fs.mkdir(folder, { recursive: true });
  const client = new MsEdgeTTS({ connectionTimeoutMs: 6000, synthesisTimeoutMs: 12000 });
  try {
    await client.setMetadata(voices[male ? 1 : 0], OUTPUT_FORMAT.AUDIO_24KHZ_96KBITRATE_MONO_MP3);
    const rate = Math.round(((Number(speed) || 1) - 1) * 100);
    const { audioFilePath } = await client.toFile(folder, text, { rate: `${rate >= 0 ? '+' : ''}${rate}%` });
    return audioFilePath;
  } finally { client.close(); }
}
