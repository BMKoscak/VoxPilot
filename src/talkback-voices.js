import path from 'node:path';
import fs from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { pipeline } from '@huggingface/transformers';
import { writeWav16kMono } from './audio-utils.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');
const MODELS_DIR = path.join(PROJECT_ROOT, 'models');
const TTS_OUT_DIR = path.join(PROJECT_ROOT, 'data', 'tts_cache');
const CUSTOM_CLIPS_DIR = path.join(PROJECT_ROOT, 'data', 'voice_clips');

export const DEFAULT_CUSTOM_VOICES = [
  {
    id: 'nova',
    name: 'Nova — Crisp Assistant',
    builtIn: true,
    engine: 'sapi-dsp',
    systemVoiceName: '',
    pitchSemitones: 1.5,
    speed: 1.06,
    volume: 95,
    bassDb: 1.5,
    trebleDb: 3.0,
    roboticMix: 0,
    style: 'friendly',
    prefixPhrase: '',
    customClipFile: ''
  },
  {
    id: 'atlas',
    name: 'Atlas — Deep Commander',
    builtIn: true,
    engine: 'sapi-dsp',
    systemVoiceName: '',
    pitchSemitones: -3.5,
    speed: 0.96,
    volume: 100,
    bassDb: 5.5,
    trebleDb: 1.0,
    roboticMix: 0,
    style: 'concise',
    prefixPhrase: '',
    customClipFile: ''
  },
  {
    id: 'cyber',
    name: 'CyberCore — Sci-Fi AI',
    builtIn: true,
    engine: 'sapi-dsp',
    systemVoiceName: '',
    pitchSemitones: -1.0,
    speed: 1.04,
    volume: 95,
    bassDb: 2.0,
    trebleDb: 4.5,
    roboticMix: 0.32,
    style: 'futuristic',
    prefixPhrase: 'Affirmative.',
    customClipFile: ''
  },
  {
    id: 'velvet',
    name: 'Velvet — Warm Companion',
    builtIn: true,
    engine: 'sapi-dsp',
    systemVoiceName: '',
    pitchSemitones: 0.6,
    speed: 0.97,
    volume: 92,
    bassDb: 4.0,
    trebleDb: -1.0,
    roboticMix: 0,
    style: 'warm',
    prefixPhrase: '',
    customClipFile: ''
  },
  {
    id: 'neural-aura',
    name: 'Aura — Local Neural AI (ONNX)',
    builtIn: true,
    engine: 'neural-mms',
    systemVoiceName: '',
    pitchSemitones: 0.5,
    speed: 1.02,
    volume: 96,
    bassDb: 2.0,
    trebleDb: 2.0,
    roboticMix: 0,
    style: 'friendly',
    prefixPhrase: '',
    customClipFile: ''
  },
  {
    id: 'blitz',
    name: 'Blitz — Ultra-Fast Minimal',
    builtIn: true,
    engine: 'sapi-dsp',
    systemVoiceName: '',
    pitchSemitones: 2.0,
    speed: 1.25,
    volume: 90,
    bassDb: 0,
    trebleDb: 2.5,
    roboticMix: 0,
    style: 'minimal',
    prefixPhrase: '',
    customClipFile: ''
  }
];

const LOCALIZED_REPLIES = {
  en: {
    ready: 'VoxPilot is ready and listening.',
    dictation_on: 'Dictation mode active. Everything you say will be typed.',
    command_mode_on: 'Command mode active.',
    typed: 'Typed.',
    unrecognized: 'Command not recognized.'
  },
  es: {
    ready: 'VoxPilot está listo.',
    dictation_on: 'Modo dictado activado.',
    command_mode_on: 'Modo de comandos activado.',
    typed: 'Escrito.',
    unrecognized: 'Comando no reconocido.'
  },
  de: {
    ready: 'VoxPilot ist bereit.',
    dictation_on: 'Diktiermodus aktiviert.',
    command_mode_on: 'Befehlsmodus aktiviert.',
    typed: 'Eingefügt.',
    unrecognized: 'Befehl nicht erkannt.'
  },
  fr: {
    ready: 'VoxPilot est prêt.',
    dictation_on: 'Mode dictée activé.',
    command_mode_on: 'Mode commande activé.',
    typed: 'Écrit.',
    unrecognized: 'Commande non reconnue.'
  },
  sl: {
    ready: 'VoxPilot je pripravljen.',
    dictation_on: 'Način narekovanja je vklopljen.',
    command_mode_on: 'Ukazni način je vklopljen.',
    typed: 'Vpisano.',
    unrecognized: 'Ukaza nisem prepoznal.'
  },
  hr: {
    ready: 'VoxPilot je spreman.',
    dictation_on: 'Način diktiranja uključen.',
    command_mode_on: 'Način naredbi uključen.',
    typed: 'Upisano.',
    unrecognized: 'Naredba nije prepoznata.'
  },
  sr: {
    ready: 'VoxPilot je spreman.',
    dictation_on: 'Režim diktiranja je uključen.',
    command_mode_on: 'Komandni režim je uključen.',
    typed: 'Upisano.',
    unrecognized: 'Komanda nije prepoznata.'
  },
  ru: {
    ready: 'Система готова.',
    dictation_on: 'Режим диктовки включен.',
    command_mode_on: 'Командный режим включен.',
    typed: 'Введено.',
    unrecognized: 'Команда не распознана.'
  }
};

export class TalkbackStudio {
  constructor(bridge) {
    this.bridge = bridge;
    this.installedVoices = [];
    this.neuralTtsPipe = null;
    this.neuralLoading = null;
  }

  async init() {
    await fs.mkdir(TTS_OUT_DIR, { recursive: true });
    await fs.mkdir(CUSTOM_CLIPS_DIR, { recursive: true });
    try {
      const res = await this.bridge.send('voices');
      this.installedVoices = Array.isArray(res.voices) ? res.voices : [];
    } catch {
      this.installedVoices = [];
    }
  }

  getInstalledVoices() {
    return this.installedVoices;
  }

  formatReplyText(intentResult, voiceProfile, langCode = 'en') {
    if (!intentResult || intentResult.replyKey === 'silent') return '';
    const langBase = (langCode && langCode !== 'auto') ? langCode.split('-')[0] : 'en';
    const dict = LOCALIZED_REPLIES[langBase] || LOCALIZED_REPLIES.en;

    let baseText = '';
    if (intentResult.replyKey && dict[intentResult.replyKey]) {
      if (intentResult.replyKey === 'typed' && voiceProfile?.style === 'minimal') {
        return '';
      }
      baseText = dict[intentResult.replyKey];
    } else {
      baseText = intentResult.spokenReply || intentResult.summary || '';
    }

    if (!baseText) return '';

    if (voiceProfile?.style === 'minimal') {
      // Shorten to crisp 1-3 words
      baseText = baseText.replace(/^(Opened|Launched|Switched to|Focused)\s+/i, '');
    } else if (voiceProfile?.prefixPhrase) {
      baseText = `${voiceProfile.prefixPhrase.trim()} ${baseText}`;
    }

    return baseText.trim();
  }

  /**
   * Generates talkback audio for the UI DSP engine (or speaks directly via OS audio
   * when no UI window is open / minimized without audio context).
   */
  async synthesize(text, voiceProfile, langCode = 'en', hasUiClient = true) {
    const cleanText = (text || '').trim();
    if (!cleanText) return null;

    const profile = voiceProfile || DEFAULT_CUSTOM_VOICES[0];

    // If user attached a custom recorded audio clip to this voice persona, allow serving it
    if (profile.customClipFile && profile.useClipForConfirmations) {
      const clipPath = path.join(CUSTOM_CLIPS_DIR, path.basename(profile.customClipFile));
      try {
        await fs.access(clipPath);
        return {
          audioUrl: `/api/voice-clips/${encodeURIComponent(path.basename(clipPath))}`,
          text: cleanText,
          dsp: this._extractDsp(profile)
        };
      } catch {}
    }

    const cultureMap = {
      en: 'en-US', es: 'es-ES', de: 'de-DE', fr: 'fr-FR', it: 'it-IT',
      pt: 'pt-PT', nl: 'nl-NL', pl: 'pl-PL', cs: 'cs-CZ', sk: 'sk-SK',
      sl: 'sl-SI', hr: 'hr-HR', sr: 'sr-RS', ru: 'ru-RU', uk: 'uk-UA',
      tr: 'tr-TR', ar: 'ar-SA', hi: 'hi-IN', zh: 'zh-CN', ja: 'ja-JP', ko: 'ko-KR'
    };
    const culture = cultureMap[(langCode || 'en').split('-')[0]] || 'en-US';

    // Clean old cached WAVs older than 2 minutes so disk stays clean
    this._pruneOldCache().catch(() => {});

    const fileName = `tb_${Date.now()}_${Math.random().toString(36).slice(2, 7)}.wav`;
    const outPath = path.join(TTS_OUT_DIR, fileName);

    // Optional Local Neural AI TTS (Xenova/mms-tts-eng ONNX)
    if (profile.engine === 'neural-mms' && (langCode === 'en' || langCode === 'auto')) {
      try {
        const pipe = await this._ensureNeuralTts();
        const out = await pipe(cleanText);
        await writeWav16kMono(outPath, out.audio, out.sampling_rate || 16000);
        return {
          audioUrl: `/api/tts-audio/${fileName}`,
          text: cleanText,
          engine: 'neural-mms',
          dsp: this._extractDsp(profile)
        };
      } catch {
        // Fallback smoothly to SAPI-DSP if offline before neural TTS model is cached
      }
    }

    // If no UI client is connected, speak directly out of Windows speakers via WinBridge
    const sapiRate = Math.round(((profile.speed || 1.0) - 1.0) * 8);
    if (!hasUiClient) {
      await this.bridge.send('speak_direct', {
        text: cleanText,
        voiceName: profile.systemVoiceName || '',
        culture,
        rate: sapiRate,
        volume: profile.volume ?? 95
      });
      return { spokenDirect: true, text: cleanText };
    }

    // Compensate SAPI speaking rate so WebAudio pitch shift preserves desired speaking speed
    const pitchRatio = Math.pow(2, Number(profile.pitchSemitones || 0) / 12);
    const compensatedSpeed = (Number(profile.speed || 1.0)) / pitchRatio;
    const compensatedSapiRate = Math.max(-10, Math.min(10, Math.round((compensatedSpeed - 1.0) * 9)));

    await this.bridge.send('synthesize_wav', {
      text: cleanText,
      voiceName: profile.systemVoiceName || '',
      culture,
      rate: compensatedSapiRate,
      volume: profile.volume ?? 95,
      outPath
    });

    return {
      audioUrl: `/api/tts-audio/${fileName}`,
      text: cleanText,
      engine: 'sapi-dsp',
      dsp: this._extractDsp(profile)
    };
  }

  _extractDsp(profile) {
    return {
      pitchSemitones: Number(profile.pitchSemitones || 0),
      speed: Number(profile.speed || 1.0),
      volume: Number(profile.volume ?? 95) / 100,
      bassDb: Number(profile.bassDb || 0),
      trebleDb: Number(profile.trebleDb || 0),
      roboticMix: Number(profile.roboticMix || 0)
    };
  }

  async _ensureNeuralTts() {
    if (this.neuralTtsPipe) return this.neuralTtsPipe;
    if (this.neuralLoading) return this.neuralLoading;
    this.neuralLoading = pipeline('text-to-audio', 'Xenova/mms-tts-eng', {
      cache_dir: MODELS_DIR,
      dtype: 'q8'
    }).then((p) => {
      this.neuralTtsPipe = p;
      this.neuralLoading = null;
      return p;
    }).catch((err) => {
      this.neuralLoading = null;
      throw err;
    });
    return this.neuralLoading;
  }

  async _pruneOldCache() {
    const files = await fs.readdir(TTS_OUT_DIR);
    const cutoff = Date.now() - 120_000;
    for (const f of files) {
      if (!f.endsWith('.wav')) continue;
      const full = path.join(TTS_OUT_DIR, f);
      const st = await fs.stat(full).catch(() => null);
      if (st && st.mtimeMs < cutoff) {
        await fs.unlink(full).catch(() => {});
      }
    }
  }
}
