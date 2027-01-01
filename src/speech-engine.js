import path from 'node:path';
import os from 'node:os';
import fs from 'node:fs/promises';
import { EventEmitter } from 'node:events';
import { fileURLToPath } from 'node:url';
import { pipeline, env, LogitsProcessor, Tensor, cat } from '@huggingface/transformers';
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
      let noSpeechProb = null;
      let avgLogprob = null;

      if (cleaned.pcm.length <= 16000 * 30) {
        // Single pass for every utterance up to 30 s: encoder once, a one-step language / no-speech check, then
        // greedy decoding with a command prompt in that language. transformers.js ignores `forced_decoder_ids`,
        // so a custom logits processor forces the language / task / no-timestamps tokens and stops decoding as
        // soon as Whisper starts looping.
        const gc = asr.model.generation_config || {};
        const langToId = gc.lang_to_id || {};
        const autoCodes = (Array.isArray(options.autoLanguages) && options.autoLanguages.length
          ? options.autoLanguages
          : ['en', 'sl']).map((c) => String(c).toLowerCase());
        // A fixed language is a strong preference, not a lock: a Slovenian command spoken while the app is set
        // to English must still be heard as Slovenian, otherwise Whisper "translates" it into English noise.
        const allowedCodes = langEntry.whisper ? [langEntry.code, ...autoCodes.filter((c) => c !== langEntry.code)] : autoCodes;
        const idOf = (c) => langToId[`<|${c}|>`];
        let allowedIds = allowedCodes.map(idOf).filter((v) => v !== undefined);
        if (allowedIds.length === 0) allowedIds = Object.values(langToId);
        const taskToId = gc.task_to_id || {};
        const taskId = taskToId[translateToEnglish ? 'translate' : 'transcribe'];
        const startId = gc.decoder_start_token_id ?? 50258;
        const tokenId = (t) => asr.tokenizer.model?.tokens_to_ids?.get?.(t);
        const noSpeechId = tokenId('<|nospeech|>') ?? tokenId('<|nocaptions|>');

        const feat = await whisperFeatures(asr, cleaned.pcm);
        // generate() only keeps kwargs listed in forward_params; without this it silently drops
        // `encoder_outputs` and runs the (expensive) encoder a second time.
        if (Array.isArray(asr.model.forward_params) && !asr.model.forward_params.includes('encoder_outputs')) {
          asr.model.forward_params.push('encoder_outputs');
        }
        // Run the encoder once and keep its output: language detection, decoding and re-scoring against known
        // command phrases (scoreCandidates) all reuse it instead of paying for the encoder again.
        const enc = await asr.model._prepare_encoder_decoder_kwargs_for_generation({
          inputs_tensor: feat.input_features,
          model_inputs: { input_features: feat.input_features },
          model_input_name: 'input_features',
          generation_config: { guidance_scale: null }
        });

        // 1. Language + "is this speech at all", from one decoder step after <|startoftranscript|> (no prompt).
        const det = await asr.model.forward({
          encoder_outputs: enc.encoder_outputs,
          decoder_input_ids: new Tensor('int64', BigInt64Array.from([BigInt(startId)]), [1, 1])
        });
        const row = /** @type {Float32Array} */ (det.logits.data).subarray(0, det.logits.dims[2]);
        const lse = logSumExp(row);
        if (noSpeechId != null) noSpeechProb = Math.exp(row[Number(noSpeechId)] - lse);
        // Whisper strongly over-predicts English for short commands in other languages (on the eval set 77 of 190
        // Slovenian clips scored English higher, while real English clips scored English higher by 2.6 or more),
        // so the user's other languages get a head start. A fixed language setting adds a smaller preference.
        const preferredId = langEntry.whisper ? idOf(langEntry.code) : undefined;
        const enId = idOf('en');
        let langId = allowedIds[0];
        let bestLogit = -Infinity;
        for (const id of allowedIds) {
          let v = row[Number(id)];
          // Only for a short list of languages the user picked (not "any language").
          if (allowedIds.length <= 4 && Number(id) !== Number(enId)) v += Number(options.nonEnglishBias ?? 2.5);
          if (Number(id) === Number(preferredId)) v += Number(options.fixedLanguageBias ?? 1.0);
          if (v > bestLogit) { bestLogit = v; langId = id; }
        }
        const langCodeOf = (id) => (Object.entries(langToId).find(([, v]) => Number(v) === Number(id))?.[0] || '').replace(/[<|>]/g, '');
        detectedLang = langCodeOf(langId) || detectedLang;

        // 2. Context prompt: typical commands in the detected language steer Whisper towards command words and
        //    proper spelling ("zavihek", not "za vijek").
        const promptText = buildPrompt(options.promptMode ?? 'lang', detectedLang, autoCodes);
        const prevId = gc.prev_sot_token_id ?? tokenId('<|startofprev|>');
        const prefix = [];
        if (promptText && prevId != null) {
          const ids = asr.tokenizer.encode(' ' + promptText, { add_special_tokens: false }).map(Number);
          prefix.push(Number(prevId), ...ids.slice(-200));
        }
        prefix.push(Number(startId));

        // Token budget from the audio length (~3 words/s, up to ~4 tokens per Slovenian word). A fixed
        // 160-token budget let a confused decoder ramble for seconds on a one-word command.
        const maxNewTokens = Math.min(160, Math.max(24, Math.round(cleaned.durationSec * 14) + 16));

        const gate = new WhisperLanguageGate([langId], taskId, gc.no_timestamps_token_id, gc.eos_token_id, prefix.length, null);
        const seq = await asr.model.generate({
          inputs: feat.input_features,
          encoder_outputs: enc.encoder_outputs,
          decoder_input_ids: prefix,
          logits_processor: [gate],
          max_new_tokens: maxNewTokens
        });
        const tokenIds = seq[0].tolist().map(Number).slice(prefix.length - 1);
        if (tokenIds.length > 1) {
          const idToLang = new Map(Object.entries(langToId).map(([tok, id]) => [Number(id), tok]));
          const langTok = idToLang.get(tokenIds[1]) || asr.tokenizer.decode([tokenIds[1]], { skip_special_tokens: false });
          const match = String(langTok).match(/^<\|([a-z]{2,3})\|>$/i);
          if (match) {
            detectedLang = match[1].toLowerCase();
          }
        }
        rawTranscript = asr.tokenizer.decode(tokenIds, { skip_special_tokens: true });
        avgLogprob = gate.textLogprobs.length ? gate.textLogprobs.reduce((a, b) => a + b, 0) / gate.textLogprobs.length : 0;
        this.lastClip = {
          encoderOutputs: enc.encoder_outputs,
          lang: detectedLang,
          startId: Number(startId),
          langToId,
          taskId: Number(taskId),
          noTimestampsId: Number(gc.no_timestamps_token_id),
          eosId: Number(Array.isArray(gc.eos_token_id) ? gc.eos_token_id[0] : gc.eos_token_id),
          text: asr.tokenizer.decode(tokenIds, { skip_special_tokens: true }).trim(),
          at: Date.now()
        };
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

      let cleanText = cleanWhisperHallucinations(rawTranscript.trim());
      const rejected = cleanText !== '' && isLikelyNonSpeech(noSpeechProb, avgLogprob, options);
      if (rejected) cleanText = '';

      return {
        text: cleanText,
        rawText: rawTranscript.trim(),
        rejected,
        noSpeechProb: noSpeechProb == null ? null : Number(noSpeechProb.toFixed(3)),
        avgLogprob: avgLogprob == null ? null : Number(avgLogprob.toFixed(3)),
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

  /**
   * Scores phrases against the most recently transcribed clip: the average log-probability Whisper gives each
   * phrase as the transcript of that audio (forced decoding, no prompt). The free transcript itself is scored
   * the same way, so the caller can tell "the audio fits this command about as well as what Whisper wrote"
   * apart from "the audio is something else". For a closed set of commands this is far more robust than
   * matching the free transcript's spelling ("Povijče glasnost" still scores best as "Povečaj glasnost").
   * @param {(string|{text: string, lang?: string})[]} phrases candidates; `lang` (e.g. "sl") selects the language
   *   token they are scored under (default: the clip's detected language)
   * @returns {Promise<{ok: boolean, lang?: string, transcript?: string, transcriptScore?: number, scores?: {text: string, lang: string, score: number}[], ms?: number}>}
   */
  async scoreCandidates(phrases, options = {}) {
    const clip = this.lastClip;
    const asr = this.asrPipeline;
    if (!clip || !asr || !Array.isArray(phrases) || phrases.length === 0) return { ok: false };
    if (Date.now() - clip.at > Number(options.maxAgeMs ?? 60000)) return { ok: false, error: 'stale clip' };
    const t0 = Date.now();
    const headFor = (lang) => {
      const id = clip.langToId[`<|${lang}|>`];
      return id === undefined ? null : [clip.startId, Number(id), clip.taskId, clip.noTimestampsId];
    };

    const items = [{ text: clip.text, lang: clip.lang }];
    for (const p of phrases) {
      const it = typeof p === 'string' ? { text: p, lang: clip.lang } : { text: String(p?.text || ''), lang: String(p?.lang || clip.lang).toLowerCase() };
      if (it.text.trim() && headFor(it.lang)) items.push(it);
    }
    if (!headFor(clip.lang)) return { ok: false };
    const HEAD = 4;
    const seqs = items.map((it) => [...headFor(it.lang), ...asr.tokenizer.encode(' ' + it.text.trim(), { add_special_tokens: false }).map(Number), clip.eosId]);
    const scores = new Array(seqs.length).fill(-Infinity);
    const batch = Number(options.batchSize ?? 8);

    for (let start = 0; start < seqs.length; start += batch) {
      const chunk = seqs.slice(start, start + batch);
      const L = Math.max(...chunk.map((s) => s.length));
      const ids = new BigInt64Array(chunk.length * L);
      chunk.forEach((s, r) => { for (let p = 0; p < L; p++) ids[r * L + p] = BigInt(p < s.length ? s[p] : clip.eosId); });
      const decoderIds = new Tensor('int64', ids, [chunk.length, L]);
      const encRep = chunk.length === 1 ? clip.encoderOutputs : cat(Array.from({ length: chunk.length }, () => clip.encoderOutputs), 0);
      const out = await asr.model.forward({ encoder_outputs: encRep, decoder_input_ids: decoderIds });
      const logits = /** @type {Float32Array} */ (out.logits.data);
      const V = out.logits.dims[2];
      chunk.forEach((s, r) => {
        let sum = 0, n = 0;
        // Position p predicts token p+1; score the text tokens and the final end-of-text.
        for (let p = HEAD - 1; p < s.length - 1; p++) {
          const row = logits.subarray((r * L + p) * V, (r * L + p + 1) * V);
          sum += row[s[p + 1]] - logSumExp(row);
          n++;
        }
        scores[start + r] = n ? sum / n : -Infinity;
      });
    }

    const ranked = items.slice(1).map((it, i) => ({ text: it.text, lang: it.lang, score: Number(scores[i + 1].toFixed(4)) }))
      .sort((a, b) => b.score - a.score);
    return {
      ok: true,
      lang: clip.lang,
      transcript: clip.text,
      transcriptScore: Number(scores[0].toFixed(4)),
      scores: ranked.slice(0, Number(options.top ?? 5)),
      ms: Date.now() - t0
    };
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

// Typical commands per language, given to Whisper as "previous text". Keep them short: a long prompt slows
// every decode step and makes Whisper more likely to repeat prompt words on noise.
const COMMAND_PROMPTS = {
  sl: 'Zbudi se. Odpri Chrome. Zapri zavihek. Klikni na prvo povezavo. Pomakni dol. Poišči recepte. Koliko je ura? Pojdi spat.',
  en: 'Wake up. Open Chrome. Close tab. Click the first link. Scroll down. Search for recipes. What time is it? Go to sleep.',
};

function buildPrompt(mode, lang, autoCodes) {
  if (mode === 'none') return '';
  if (mode === 'bi') {
    return [...new Set([lang, ...autoCodes])].map((c) => COMMAND_PROMPTS[c]).filter(Boolean).join(' ');
  }
  return COMMAND_PROMPTS[lang] || '';
}

/**
 * Decides whether a decoded clip was really speech. Whisper's own signal: the probability of <|nospeech|>
 * right after <|startoftranscript|>, combined with how confident the decoded text was (average log-prob).
 */
function isLikelyNonSpeech(noSpeechProb, avgLogprob, options = {}) {
  if (noSpeechProb == null || avgLogprob == null) return false;
  const nsp = Number(options.noSpeechThreshold ?? 0.5);
  const lp = Number(options.logprobThreshold ?? -0.9);
  // Measured on the eval set: noise 0.78–0.92, real speech (clean, fast or noisy) at most ~0.52.
  if (noSpeechProb > Number(options.noSpeechHardThreshold ?? 0.7)) return true;
  if (noSpeechProb > nsp && avgLogprob < lp) return true;
  return avgLogprob < Number(options.garbageLogprob ?? -1.6);
}

/**
 * Whisper decoder control. Positions are counted after the prompt prefix (which ends in <|startoftranscript|>):
 *   step 1 (<|lang|>)        -> only the allowed language tokens (+ preference bias); records P(<|nospeech|>)
 *   step 2 (<|task|>)        -> forced transcribe / translate
 *   step 3 (<|notimestamps|>) -> forced
 *   step 4 (first text token) -> no immediate end-of-text
 *   later                    -> end-of-text when the text starts looping
 * Text steps record the log-prob of the (greedy) choice for a confidence score.
 */
class WhisperLanguageGate extends LogitsProcessor {
  constructor(allowedLangIds, taskId, noTimestampsId, eosId, prefixLen = 1, noSpeechId = null, bias = new Map()) {
    super();
    this.allowed = new Set(allowedLangIds.map(Number));
    this.taskId = taskId;
    this.noTimestampsId = noTimestampsId;
    this.eosId = Array.isArray(eosId) ? eosId[0] : eosId;
    this.prefixLen = prefixLen;
    this.noSpeechId = noSpeechId == null ? null : Number(noSpeechId);
    this.bias = bias;
    this.noSpeechProb = null;
    this.textLogprobs = [];
  }

  _call(inputIds, logits) {
    for (let i = 0; i < inputIds.length; i++) {
      const step = inputIds[i].length - this.prefixLen + 1;
      const data = /** @type {Float32Array} */ (logits[i].data);
      if (step === 1) {
        if (this.noSpeechId != null) {
          this.noSpeechProb = Math.exp(data[this.noSpeechId] - logSumExp(data));
        }
        for (let t = 0; t < data.length; t++) {
          if (!this.allowed.has(t)) data[t] = -Infinity;
          else if (this.bias.has(t)) data[t] += this.bias.get(t);
        }
      } else if (step === 2 && this.taskId != null) {
        forceToken(data, this.taskId);
      } else if (step === 3 && this.noTimestampsId != null) {
        forceToken(data, this.noTimestampsId);
      } else if (step >= 4) {
        if (step === 4 && this.eosId != null) data[Number(this.eosId)] = -Infinity;
        if (step > 6 && this.eosId != null && isLooping(inputIds[i], this.prefixLen + 3)) {
          // Repetition loop: end the transcript now instead of burning the whole token budget.
          forceToken(data, this.eosId);
          continue;
        }
        let max = -Infinity;
        for (let t = 0; t < data.length; t++) if (data[t] > max) max = data[t];
        this.textLogprobs.push(max - logSumExp(data));
      }
    }
    return logits;
  }
}

/**
 * Whisper log-mel features, identical to `asr.processor(pcm)` but computed only over the real audio.
 * The stock extractor zero-pads every clip to 30 s and runs the STFT over all 3000 frames (~0.5 s on a
 * laptop CPU for a 2 s command); frames that only see the zero padding always get the same floor value,
 * so they are filled in directly.
 */
export async function whisperFeatures(asr, pcm) {
  const fe = asr.processor?.feature_extractor;
  const cfg = fe?.config;
  if (!fe || typeof fe._extract_fbank_features !== 'function' || !cfg?.hop_length || !cfg?.n_fft
    || pcm.length >= (cfg.n_samples ?? 480000) - cfg.n_fft) {
    return asr.processor(pcm);
  }
  const hop = cfg.hop_length;
  const totalFrames = cfg.nb_max_frames ?? 3000;
  const shortLen = Math.ceil((pcm.length + cfg.n_fft) / hop) * hop;
  const waveform = new Float32Array(shortLen);
  waveform.set(pcm);
  const part = await fe._extract_fbank_features(waveform);
  const [mels, frames] = part.dims;
  const src = /** @type {Float32Array} */ (part.data);
  let maxNorm = -Infinity;
  for (let i = 0; i < src.length; i++) if (src[i] > maxNorm) maxNorm = src[i];
  // Normalisation is (max(x, max - 8) + 4) / 4 with x = log10(mel floor 1e-10) = -10 for silent frames.
  const maxLog = maxNorm * 4 - 4;
  const fill = (Math.max(-10, maxLog - 8) + 4) / 4;
  const out = new Float32Array(mels * totalFrames).fill(fill);
  const keep = Math.min(frames, totalFrames);
  for (let m = 0; m < mels; m++) out.set(src.subarray(m * frames, m * frames + keep), m * totalFrames);
  return { input_features: new Tensor('float32', out, [1, mels, totalFrames]) };
}

function logSumExp(data) {
  let max = -Infinity;
  for (let t = 0; t < data.length; t++) if (data[t] > max) max = data[t];
  if (max === -Infinity) return max;
  let sum = 0;
  for (let t = 0; t < data.length; t++) sum += Math.exp(data[t] - max);
  return max + Math.log(sum);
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
