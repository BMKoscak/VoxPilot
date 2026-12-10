import path from 'node:path';
import os from 'node:os';
import fs from 'node:fs/promises';
import { EventEmitter } from 'node:events';
import { fileURLToPath } from 'node:url';
import { pipeline, env, LogitsProcessor } from '@huggingface/transformers';
import { preprocessPcm16k, writeWav16kMono } from './audio-utils.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');
const MODELS_DIR = path.join(PROJECT_ROOT, 'models');

env.cacheDir = MODELS_DIR;
env.allowLocalModels = true;
env.allowRemoteModels = true;

export const MODEL_CATALOG = [
  {
    id: 'whisper-tiny',
    repo: 'Xenova/whisper-tiny',
    name: 'Whisper Tiny (Quantized INT8)',
    sizeLabel: '~41 MB',
    ramEstimateMb: 95,
    tier: 'low-end',
    badge: 'Best for Low-End PCs',
    multilingual: true,
    description: 'Fastest local AI model. Runs smoothly on dual-core CPUs with minimal RAM across 99 languages.'
  },
  {
    id: 'whisper-base',
    repo: 'Xenova/whisper-base',
    name: 'Whisper Base (Quantized INT8)',
    sizeLabel: '~77 MB',
    ramEstimateMb: 155,
    tier: 'balanced',
    badge: 'Balanced Accuracy',
    multilingual: true,
    description: 'Sharper recognition for accents and multilingual dictation while staying lightweight on CPU.'
  },
  {
    id: 'whisper-small',
    repo: 'Xenova/whisper-small',
    name: 'Whisper Small (Quantized INT8)',
    sizeLabel: '~245 MB',
    ramEstimateMb: 360,
    tier: 'high',
    badge: 'High Accuracy',
    multilingual: true,
    description: 'Studio-grade local multilingual recognition for stronger CPUs and complex dictation.'
  },
  {
    id: 'windows-sapi',
    repo: 'native://windows-sapi',
    name: 'Windows Offline SAPI Engine',
    sizeLabel: '0 MB Download',
    ramEstimateMb: 12,
    tier: 'ultra-light',
    badge: 'Zero RAM / Instant Offline',
    multilingual: true,
    description: 'Uses built-in Windows offline speech packs with near-zero memory footprint and zero model download.'
  }
];

export const SUPPORTED_LANGUAGES = [
  { code: 'auto', whisper: null, culture: '', label: 'Auto-Detect Language (Multilingual)' },
  { code: 'en', whisper: 'english', culture: 'en-US', label: 'English' },
  { code: 'es', whisper: 'spanish', culture: 'es-ES', label: 'Español (Spanish)' },
  { code: 'de', whisper: 'german', culture: 'de-DE', label: 'Deutsch (German)' },
  { code: 'fr', whisper: 'french', culture: 'fr-FR', label: 'Français (French)' },
  { code: 'it', whisper: 'italian', culture: 'it-IT', label: 'Italiano (Italian)' },
  { code: 'pt', whisper: 'portuguese', culture: 'pt-PT', label: 'Português (Portuguese)' },
  { code: 'nl', whisper: 'dutch', culture: 'nl-NL', label: 'Nederlands (Dutch)' },
  { code: 'pl', whisper: 'polish', culture: 'pl-PL', label: 'Polski (Polish)' },
  { code: 'cs', whisper: 'czech', culture: 'cs-CZ', label: 'Čeština (Czech)' },
  { code: 'sk', whisper: 'slovak', culture: 'sk-SK', label: 'Slovenčina (Slovak)' },
  { code: 'sl', whisper: 'slovenian', culture: 'sl-SI', label: 'Slovenščina (Slovenian)' },
  { code: 'hr', whisper: 'croatian', culture: 'hr-HR', label: 'Hrvatski (Croatian)' },
  { code: 'sr', whisper: 'serbian', culture: 'sr-RS', label: 'Српски / Srpski (Serbian)' },
  { code: 'ru', whisper: 'russian', culture: 'ru-RU', label: 'Русский (Russian)' },
  { code: 'uk', whisper: 'ukrainian', culture: 'uk-UA', label: 'Українська (Ukrainian)' },
  { code: 'tr', whisper: 'turkish', culture: 'tr-TR', label: 'Türkçe (Turkish)' },
  { code: 'ar', whisper: 'arabic', culture: 'ar-SA', label: 'العربية (Arabic)' },
  { code: 'hi', whisper: 'hindi', culture: 'hi-IN', label: 'हिन्दी (Hindi)' },
  { code: 'zh', whisper: 'chinese', culture: 'zh-CN', label: '中文 (Chinese)' },
  { code: 'ja', whisper: 'japanese', culture: 'ja-JP', label: '日本語 (Japanese)' },
  { code: 'ko', whisper: 'korean', culture: 'ko-KR', label: '한국어 (Korean)' },
  { code: 'vi', whisper: 'vietnamese', culture: 'vi-VN', label: 'Tiếng Việt (Vietnamese)' },
  { code: 'sv', whisper: 'swedish', culture: 'sv-SE', label: 'Svenska (Swedish)' },
  { code: 'ro', whisper: 'romanian', culture: 'ro-RO', label: 'Română (Romanian)' },
  { code: 'hu', whisper: 'hungarian', culture: 'hu-HU', label: 'Magyar (Hungarian)' },
  { code: 'el', whisper: 'greek', culture: 'el-GR', label: 'Ελληνικά (Greek)' }
];

export class LocalSpeechEngine extends EventEmitter {
  constructor(bridge) {
    super();
    this.bridge = bridge;
    this.activeModelId = 'whisper-tiny';
    this.asrPipeline = null;
    this.loadedRepo = null;
    this.loadedEcoMode = null;
    this.loadingPromise = null;
    this.status = 'idle'; // idle | downloading | ready | error
    this.lastError = null;
    this.downloadProgress = 0;
  }

  getCatalogWithStatus() {
    return MODEL_CATALOG.map((m) => ({
      ...m,
      active: m.id === this.activeModelId,
      loaded: (m.id === 'windows-sapi' && this.activeModelId === 'windows-sapi') || (m.repo === this.loadedRepo && this.asrPipeline !== null)
    }));
  }

  async ensureModel(modelId = this.activeModelId, ecoMode = true) {
    const spec = MODEL_CATALOG.find((m) => m.id === modelId) || MODEL_CATALOG[0];
    this.activeModelId = spec.id;

    if (spec.id === 'windows-sapi') {
      if (this.asrPipeline && typeof this.asrPipeline.dispose === 'function') {
        try { await this.asrPipeline.dispose(); } catch {}
      }
      this.asrPipeline = null;
      this.loadedRepo = null;
      this.status = 'ready';
      this.emit('status', { status: 'ready', modelId: spec.id, progress: 100 });
      return null;
    }

    if (this.asrPipeline && this.loadedRepo === spec.repo && this.loadedEcoMode === ecoMode) {
      return this.asrPipeline;
    }

    if (this.loadingPromise) {
      return this.loadingPromise;
    }

    this.loadingPromise = (async () => {
      try {
        if (this.asrPipeline && typeof this.asrPipeline.dispose === 'function') {
          try { await this.asrPipeline.dispose(); } catch {}
          this.asrPipeline = null;
        }

        await fs.mkdir(MODELS_DIR, { recursive: true });
        this.status = 'downloading';
        this.lastError = null;
        // Thread count dominates Whisper latency on CPU. Eco mode used to pin 2 threads,
        // which made every command take seconds; use half the cores in eco, almost all otherwise.
        const cpuCount = Math.max(1, os.cpus().length);
        const intraThreads = ecoMode
          ? Math.max(2, Math.min(4, Math.floor(cpuCount / 2)))
          : Math.max(2, Math.min(8, cpuCount - 1));

        this.emit('status', {
          status: 'downloading',
          modelId: spec.id,
          repo: spec.repo,
          progress: 2,
          detail: `Loading ${spec.name} (${intraThreads} CPU threads)...`
        });

        const fileProgress = new Map();
        const loadWithMode = (localOnly) => pipeline('automatic-speech-recognition', spec.repo, {
          dtype: 'q8',
          cache_dir: MODELS_DIR,
          local_files_only: localOnly,
          session_options: {
            intraOpNumThreads: intraThreads,
            interOpNumThreads: 1
          },
          progress_callback: (info) => {
            if (info.status === 'progress' && info.file) {
              fileProgress.set(info.file, info.progress || 0);
              let sum = 0;
              for (const v of fileProgress.values()) sum += v;
              const avg = Math.round(sum / Math.max(1, fileProgress.size));
              this.downloadProgress = avg;
              this.emit('status', {
                status: 'downloading',
                modelId: spec.id,
                file: info.file,
                progress: avg,
                detail: `Downloading ${path.basename(info.file)} (${avg}%)`
              });
            } else if (info.status === 'ready') {
              this.downloadProgress = 100;
            }
          }
        });

        let pipe;
        try {
          pipe = await loadWithMode(true);
        } catch {
          pipe = await loadWithMode(false);
        }

        this.asrPipeline = pipe;
        this.loadedRepo = spec.repo;
        this.loadedEcoMode = ecoMode;
        this.status = 'ready';
        this.emit('status', {
          status: 'ready',
          modelId: spec.id,
          progress: 100,
          detail: `${spec.name} ready on local CPU`
        });
        return pipe;
      } catch (err) {
        this.status = 'error';
        this.lastError = err.message;
        this.emit('status', {
          status: 'error',
          modelId: spec.id,
          error: err.message
        });
        throw err;
      } finally {
        this.loadingPromise = null;
      }
    })();

    return this.loadingPromise;
  }

  /**
   * Transcribes 16 kHz mono Float32Array audio using the selected local AI model
   * (with automatic fallback to Windows Offline SAPI if offline before model cache).
   */
  async transcribePcm16k(rawFloat32, options = {}) {
    const startedAt = Date.now();
    const modelId = options.modelId || this.activeModelId || 'whisper-tiny';
    const langCode = options.language || 'auto';
    const translateToEnglish = Boolean(options.translateToEnglish);
    const ecoMode = options.ecoMode !== false;

    const cleaned = preprocessPcm16k(rawFloat32, 16000);
    if (cleaned.pcm.length < 2400) {
      return {
        text: '',
        skipped: true,
        reason: 'Audio too short or silent',
        durationSec: cleaned.durationSec,
        latencyMs: Date.now() - startedAt
      };
    }

    const langEntry = SUPPORTED_LANGUAGES.find((l) => l.code === langCode) || SUPPORTED_LANGUAGES[0];

    // Path A: Windows Offline SAPI
    if (modelId === 'windows-sapi') {
      return this._transcribeViaSapi(cleaned.pcm, langEntry.culture, startedAt, cleaned.durationSec);
    }

    // Path B: Local Whisper ONNX quantized model
    try {
      const asr = await this.ensureModel(modelId, ecoMode);
      let rawTranscript = '';
      let detectedLang = langCode !== 'auto' ? langCode : 'en';

      if (cleaned.pcm.length <= 16000 * 30) {
        // Single pass for every utterance up to 30 s. transformers.js ignores `forced_decoder_ids`, so a
        // custom logits processor restricts the language token (the chosen language, or the user's likely
        // languages in auto mode, e.g. Slovenian + English), forces the task / no-timestamps tokens and
        // stops decoding as soon as Whisper starts looping ("zbudi se zbudi se zbudi se ...").
        const gc = asr.model.generation_config || {};
        const langToId = gc.lang_to_id || {};
        const allowedCodes = langEntry.whisper
          ? [langEntry.code]
          : (Array.isArray(options.autoLanguages) ? options.autoLanguages : []);
        let allowedIds = allowedCodes
          .map((c) => langToId[`<|${String(c).toLowerCase()}|>`])
          .filter((v) => v !== undefined);
        if (allowedIds.length === 0) allowedIds = Object.values(langToId);
        const taskToId = gc.task_to_id || {};
        const taskId = taskToId[translateToEnglish ? 'translate' : 'transcribe'];
        const startId = gc.decoder_start_token_id ?? 50258;

        // Token budget from the audio length (~3 words/s, up to ~4 tokens per Slovenian word). A fixed
        // 160-token budget let a confused decoder ramble for seconds on a one-word command.
        const maxNewTokens = Math.min(160, Math.max(24, Math.round(cleaned.durationSec * 14) + 16));

        const feat = await asr.processor(cleaned.pcm);
        const seq = await asr.model.generate({
          inputs: feat.input_features,
          decoder_input_ids: [startId],
          logits_processor: [new WhisperLanguageGate(allowedIds, taskId, gc.no_timestamps_token_id, gc.eos_token_id)],
          max_new_tokens: maxNewTokens
        });
        const tokenIds = seq[0].tolist().map(Number);
        if (tokenIds.length > 1) {
          const idToLang = new Map(Object.entries(langToId).map(([tok, id]) => [Number(id), tok]));
          const langTok = idToLang.get(tokenIds[1]) || asr.tokenizer.decode([tokenIds[1]], { skip_special_tokens: false });
          const match = String(langTok).match(/^<\|([a-z]{2,3})\|>$/i);
          if (match) {
            detectedLang = match[1].toLowerCase();
          }
        }
        rawTranscript = asr.tokenizer.decode(tokenIds, { skip_special_tokens: true });
      } else {
        const isLong = cleaned.pcm.length > 16000 * 30;
        const whisperOpts = {
          return_timestamps: false,
          max_new_tokens: 160,
          task: translateToEnglish ? 'translate' : 'transcribe'
        };
        if (isLong) {
          whisperOpts.chunk_length_s = 30;
          whisperOpts.stride_length_s = 5;
        }
        // Long auto-detect audio (>30 s) falls back to the user's last detected language.
        whisperOpts.language = langEntry.whisper
          || (SUPPORTED_LANGUAGES.find((l) => l.code === options.fallbackLanguage)?.whisper)
          || 'english';
        const out = await asr(cleaned.pcm, whisperOpts);
        rawTranscript = out?.text || '';
      }

      const cleanText = cleanWhisperHallucinations(rawTranscript.trim());

      return {
        text: cleanText,
        engine: modelId,
        language: langCode,
        detectedLanguage: detectedLang,
        translated: translateToEnglish,
        durationSec: cleaned.durationSec,
        latencyMs: Date.now() - startedAt
      };
    } catch (whisperErr) {
      // Fallback to offline Windows SAPI if model couldn't download due to no internet
      try {
        const fallback = await this._transcribeViaSapi(cleaned.pcm, langEntry.culture, startedAt, cleaned.durationSec);
        return {
          ...fallback,
          fallbackFrom: modelId,
          warning: `Whisper model unavailable (${whisperErr.message}); used offline Windows SAPI.`
        };
      } catch {
        throw whisperErr;
      }
    }
  }

  async _transcribeViaSapi(pcm16k, culture, startedAt, durationSec) {
    const tmpDir = path.join(PROJECT_ROOT, 'data', 'tmp');
    await fs.mkdir(tmpDir, { recursive: true });
    const wavFile = path.join(tmpDir, `utt_${Date.now()}_${Math.random().toString(36).slice(2, 7)}.wav`);
    try {
      await writeWav16kMono(wavFile, pcm16k, 16000);
      const res = await this.bridge.send('recognize_wav', { wavPath: wavFile, culture: culture || '' }, 15000);
      return {
        text: (res.text || '').trim(),
        engine: 'windows-sapi',
        language: res.language || culture || 'en-US',
        confidence: res.confidence,
        durationSec,
        latencyMs: Date.now() - startedAt
      };
    } finally {
      fs.unlink(wavFile).catch(() => {});
    }
  }
}

/**
 * Whisper decoder prefix control for auto-detect mode:
 *   step 1 (<|lang|>)        -> only the allowed language tokens
 *   step 2 (<|task|>)        -> forced transcribe / translate
 *   step 3 (<|notimestamps|>) -> forced
 *   step 4 (first text token) -> no immediate end-of-text
 */
class WhisperLanguageGate extends LogitsProcessor {
  constructor(allowedLangIds, taskId, noTimestampsId, eosId) {
    super();
    this.allowed = new Set(allowedLangIds.map(Number));
    this.taskId = taskId;
    this.noTimestampsId = noTimestampsId;
    this.eosId = Array.isArray(eosId) ? eosId[0] : eosId;
  }

  _call(inputIds, logits) {
    for (let i = 0; i < inputIds.length; i++) {
      const len = inputIds[i].length;
      const data = /** @type {Float32Array} */ (logits[i].data);
      if (len === 1) {
        for (let t = 0; t < data.length; t++) {
          if (!this.allowed.has(t)) data[t] = -Infinity;
        }
      } else if (len === 2 && this.taskId != null) {
        forceToken(data, this.taskId);
      } else if (len === 3 && this.noTimestampsId != null) {
        forceToken(data, this.noTimestampsId);
      } else if (len === 4 && this.eosId != null) {
        data[Number(this.eosId)] = -Infinity;
      } else if (len > 6 && this.eosId != null && isLooping(inputIds[i], 4)) {
        // Repetition loop: end the transcript now instead of burning the whole token budget.
        forceToken(data, this.eosId);
      }
    }
    return logits;
  }
}

/** True when the text tokens end in the same n-gram repeated (1-gram ×5, 2-gram ×4, 3..6-gram ×3). */
function isLooping(ids, textStart) {
  const seq = [];
  for (let i = textStart; i < ids.length; i++) seq.push(Number(ids[i]));
  for (let k = 1; k <= 6; k++) {
    const reps = k === 1 ? 5 : k === 2 ? 4 : 3;
    if (seq.length < k * reps) continue;
    let loop = true;
    const end = seq.length;
    for (let r = 1; r < reps && loop; r++) {
      for (let j = 0; j < k; j++) {
        if (seq[end - 1 - j] !== seq[end - 1 - j - r * k]) { loop = false; break; }
      }
    }
    if (loop) return true;
  }
  return false;
}

function forceToken(data, tokenId) {
  const keep = Number(tokenId);
  for (let t = 0; t < data.length; t++) {
    if (t !== keep) data[t] = -Infinity;
  }
  data[keep] = 0;
}

// Phrases Whisper invents on silence / breathing / keyboard noise (it was trained on subtitled video).
const HALLUCINATION_ONLY = [
  /^thank you\.?$/i, /^thanks for watching!?\.?$/i, /^thank you for watching!?\.?$/i,
  /^please subscribe.*$/i, /^subtitles by.*$/i, /amara\.org/i, /^you$/i, /^bye\.?$/i,
  /^hvala\.?$/i, /^hvala za ogled\.?$/i, /^hvala za pozornost\.?$/i, /^podnapis.*$/i,
  /^prevedl.*$/i, /^vielen dank\.?$/i, /^untertitel.*$/i, /^gracias\.?$/i,
  /^\.+$/, /^…$/
];

function cleanWhisperHallucinations(text) {
  if (!text) return '';
  const stripped = text
    .replace(/\[BLANK_AUDIO\]/gi, '')
    .replace(/\(blank audio\)/gi, '')
    .replace(/\[Silence\]/gi, '')
    .replace(/^\s*\[.*?\]\s*$/g, '')
    .replace(/^\s*\(.*?\)\s*$/g, '')
    .replace(/\s+/g, ' ')
    .trim()
    // Collapse a phrase repeated back to back ("zbudi se zbudi se zbudi se" → "zbudi se").
    .replace(/(^|[\s,.!?])(\S.{0,40}?)(?:[\s,.!?]+\2){2,}(?=$|[\s,.!?])/giu, '$1$2')
    .trim();
  if (HALLUCINATION_ONLY.some((re) => re.test(stripped))) return '';
  return stripped;
}
