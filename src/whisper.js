import { pipeline, LogitsProcessor, Tensor, cat } from '@huggingface/transformers';
import './paths.js';
import { preprocessPcm16k } from './audio.js';
import { openingSimilarity } from './phonetic.js';
import { sessionOptions, whenUnlocked } from './session.js';

export const WHISPER_MODELS = {
  'whisper-tiny': 'Xenova/whisper-tiny',
  'whisper-base': 'Xenova/whisper-base',
  'whisper-small': 'Xenova/whisper-small',
};

/** Limits for accepting a wake phrase the user made up. The built-in phrases have their own detector, see wake.js. */
export const WAKE_LIMITS = { similarity: 0.78, weakSimilarity: 0.5, minScore: -1.5, maxGap: 0.75, noSpeech: 0.75 };

/** Spoken English leads by 3.7 or more on the test set; Slovenian taken for English by at most 2.6. */
const UNSURE_LEAD = 3.2;
const REPEATED_PROMPT = -0.55;

export class Whisper {
  #asr; #ids; #clip = null;

  constructor(asr) {
    this.#asr = asr;
    const gc = asr.model.generation_config || {};
    const tokenId = (t) => asr.tokenizer.model?.tokens_to_ids?.get?.(t);
    const eos = Array.isArray(gc.eos_token_id) ? gc.eos_token_id[0] : gc.eos_token_id;
    this.#ids = {
      languages: gc.lang_to_id || {},
      transcribe: Number(gc.task_to_id?.transcribe),
      translate: Number(gc.task_to_id?.translate),
      start: Number(gc.decoder_start_token_id ?? 50258),
      previous: gc.prev_sot_token_id ?? tokenId('<|startofprev|>'),
      noTimestamps: Number(gc.no_timestamps_token_id),
      noSpeech: tokenId('<|nospeech|>') ?? tokenId('<|nocaptions|>'),
      eos: Number(eos),
    };
    // generate() silently drops keyword arguments missing from this list and would run the encoder twice.
    if (Array.isArray(asr.model.forward_params) && !asr.model.forward_params.includes('encoder_outputs'))
      asr.model.forward_params.push('encoder_outputs');
  }

  /** @param {(phase: 'downloading'|'loading', percent: number) => void} onStatus */
  static async load(modelId, threads, onStatus = () => {}) {
    const repo = WHISPER_MODELS[modelId];
    if (!repo) throw new Error(`Unknown speech model "${modelId}".`);
    const create = (options) => whenUnlocked(() => pipeline('automatic-speech-recognition', repo, {
      dtype: 'q8',
      session_options: sessionOptions(threads),
      ...options,
    }));
    onStatus('loading', 0);
    try { return new Whisper(await create({ local_files_only: true })); }
    catch { /* not on this computer yet */ }

    const files = new Map();
    return new Whisper(await create({
      progress_callback: (info) => {
        if (info.status !== 'progress' || !info.total) return;
        files.set(info.file, [info.loaded, info.total]);
        let loaded = 0, total = 0;
        for (const [l, t] of files.values()) { loaded += l; total += t; }
        onStatus('downloading', Math.min(99, Math.round((loaded / total) * 100)));
      },
    }));
  }

  async dispose() {
    this.#clip = null;
    await this.#asr.dispose?.();
  }

  /** Runs the encoder once; everything after it reuses the result. */
  async #encode(pcm) {
    const feat = await whisperFeatures(this.#asr, pcm);
    const prepared = await this.#asr.model._prepare_encoder_decoder_kwargs_for_generation({
      inputs_tensor: feat.input_features,
      model_inputs: { input_features: feat.input_features },
      model_input_name: 'input_features',
      generation_config: { guidance_scale: null },
    });
    return { features: feat.input_features, encoder: prepared.encoder_outputs };
  }

  /** One decoder step after <|startoftranscript|>: which language, and is this speech at all? */
  async #detect(encoder, codes, { preferred = null, nonEnglishBias = 2.5, fixedLanguageBias = 1.0 } = {}) {
    const out = await this.#asr.model.forward({
      encoder_outputs: encoder,
      decoder_input_ids: new Tensor('int64', BigInt64Array.from([BigInt(this.#ids.start)]), [1, 1]),
    });
    const row = /** @type {Float32Array} */ (out.logits.data).subarray(0, out.logits.dims[2]);
    const noSpeech = this.#ids.noSpeech == null ? null : Math.exp(row[Number(this.#ids.noSpeech)] - logSumExp(row));
    // Whisper strongly over-predicts English for short commands in other languages (on the test set 77 of 190
    // Slovenian clips scored English higher, while real English clips led by 2.6 or more), so the user's other
    // languages get a head start. A fixed language setting adds a smaller preference.
    let language = codes[0], runnerUp = codes[0], best = -Infinity, second = -Infinity;
    for (const code of codes) {
      let score = row[Number(this.#ids.languages[`<|${code}|>`])];
      if (codes.length <= 4 && code !== 'en') score += nonEnglishBias;
      if (code === preferred) score += fixedLanguageBias;
      if (score > best) { second = best; runnerUp = language; best = score; language = code; }
      else if (score > second) { second = score; runnerUp = code; }
    }
    return { language, runnerUp, lead: best - second, noSpeech };
  }

  #known(codes) {
    const known = [...new Set(codes.map((c) => String(c).toLowerCase()))].filter((c) => this.#ids.languages[`<|${c}|>`] !== undefined);
    return known.length ? known : ['en'];
  }

  async #decode({ features, encoder }, language, { task, prompt = '', maxTokens }) {
    const prefix = [];
    if (prompt && this.#ids.previous != null)
      prefix.push(Number(this.#ids.previous), ...this.#tokens(prompt).slice(-200));
    prefix.push(this.#ids.start);
    const forced = [Number(this.#ids.languages[`<|${language}|>`]), task, this.#ids.noTimestamps];
    const control = new DecoderControl(forced, this.#ids.eos, prefix.length);
    const output = await this.#asr.model.generate({
      inputs: features,
      encoder_outputs: encoder,
      decoder_input_ids: prefix,
      logits_processor: [control],
      max_new_tokens: maxTokens + forced.length,
    });
    const ids = output[0].tolist().map(Number).slice(prefix.length - 1);
    const logprobs = control.textLogprobs;
    return {
      text: this.#asr.tokenizer.decode(ids, { skip_special_tokens: true }).trim(),
      confidence: logprobs.length ? logprobs.reduce((a, b) => a + b, 0) / logprobs.length : 0,
    };
  }

  #tokens(text) {
    return this.#asr.tokenizer.encode(' ' + text.trim(), { add_special_tokens: false }).map(Number);
  }

  /**
   * @param {Float32Array} audio 16 kHz mono
   * @param {{ language?: string, autoLanguages?: string[], translateToEnglish?: boolean, promptMode?: string }} options
   */
  async transcribe(audio, options = {}) {
    const startedAt = Date.now();
    const cleaned = preprocessPcm16k(audio, 16000);
    this.#clip = null;
    if (cleaned.pcm.length < 2400) return { text: '', rawText: '', skipped: true, durationSec: cleaned.durationSec, latencyMs: Date.now() - startedAt };

    const pcm = cleaned.pcm.length > 480000 ? cleaned.pcm.subarray(0, 480000) : cleaned.pcm;
    const fixed = options.language && options.language !== 'auto' ? options.language : null;
    const auto = options.autoLanguages?.length ? options.autoLanguages : ['en'];
    // A fixed language is a strong preference, not a lock: a Slovenian command spoken while the app is set to English
    // must still be heard as Slovenian, otherwise Whisper "translates" it into English noise.
    const codes = this.#known(fixed ? [fixed, ...auto] : auto);

    const encoded = await this.#encode(pcm);
    const { language: detected, runnerUp, lead, noSpeech } = await this.#detect(encoded.encoder, codes, { ...options, preferred: fixed });
    const decode = (lang, promptMode = options.promptMode ?? 'lang') => this.#decode(encoded, lang, {
      task: options.translateToEnglish ? this.#ids.translate : this.#ids.transcribe,
      // Typical commands as "previous text" steer Whisper towards command words ("zavihek", not "za vijek").
      prompt: buildPrompt(promptMode, lang, auto),
      // About 3 words a second and up to 4 tokens per Slovenian word.
      maxTokens: Math.min(160, Math.max(24, Math.round(cleaned.durationSec * 14) + 16)),
    });
    let language = detected;
    let { text: raw, confidence } = await decode(language);
    // Short Slovenian commands are sometimes taken for English, and Whisper then makes up an English sentence ("Koliko
    // je ura" became "Go to sleep"). Real English is far ahead of the other languages, so this rarely costs time.
    if (language === 'en' && lead < UNSURE_LEAD && !options.translateToEnglish) {
      const other = await decode(runnerUp);
      if (other.confidence > confidence) { language = runnerUp; raw = other.text; confidence = other.confidence; }
    }
    // Out of unclear talk Whisper sometimes just repeats an example from the prompt, and that would be run as a command.
    // It is unsure when it does ("Hej, kako si kaj" became "Open Chrome" at -0.85; spoken, that is -0.03 to -0.4).
    if (confidence < REPEATED_PROMPT && repeatsPrompt(raw, language)) ({ text: raw, confidence } = await decode(language, 'none'));
    this.#clip = { encoder: encoded.encoder, language, text: raw, at: Date.now() };

    let text = cleanWhisperHallucinations(raw);
    const rejected = text !== '' && isLikelyNonSpeech(noSpeech, confidence, options);
    if (rejected) text = '';
    return {
      text, rawText: raw, rejected, detectedLanguage: language,
      noSpeechProb: noSpeech == null ? null : Number(noSpeech.toFixed(3)),
      avgLogprob: Number(confidence.toFixed(3)),
      durationSec: cleaned.durationSec,
      latencyMs: Date.now() - startedAt,
    };
  }

  /**
   * Scores phrases against the last transcribed clip: the average log-probability of each phrase as the transcript of
   * that audio. The free transcript is scored the same way, so the caller can tell "fits about as well as what Whisper
   * wrote" from "the audio is something else". For a closed set of commands this is far more robust than matching
   * spelling ("Povijče glasnost" still scores best as "Povečaj glasnost").
   */
  async scoreCandidates(phrases, { top = 5, maxAgeMs = 60000 } = {}) {
    const clip = this.#clip;
    if (!clip || !phrases.length || Date.now() - clip.at > maxAgeMs) return { ok: false };
    const startedAt = Date.now();
    const items = phrases.filter((p) => p.text?.trim() && this.#ids.languages[`<|${p.lang}|>`] !== undefined);
    const scores = await this.#score(clip.encoder, [{ text: clip.text, lang: clip.language }, ...items]);
    return {
      ok: true, lang: clip.language, transcript: clip.text, transcriptScore: Number(scores[0].toFixed(4)),
      scores: items.map((p, i) => ({ ...p, score: Number(scores[i + 1].toFixed(4)) })).sort((a, b) => b.score - a.score).slice(0, top),
      ms: Date.now() - startedAt,
    };
  }

  /** @param {boolean} whole also score the end of the text, i.e. that nothing follows the phrase */
  async #score(encoder, items, whole = true) {
    const HEAD = 4, BATCH = 3; // every phrase in a batch needs its own copy of the audio, about 40 MB
    const sequences = items.map((it) => [
      this.#ids.start, Number(this.#ids.languages[`<|${it.lang}|>`]), this.#ids.transcribe, this.#ids.noTimestamps,
      ...this.#tokens(it.text), this.#ids.eos,
    ]);
    const scores = [];
    for (let at = 0; at < sequences.length; at += BATCH) {
      const chunk = sequences.slice(at, at + BATCH);
      const length = Math.max(...chunk.map((s) => s.length));
      const ids = new BigInt64Array(chunk.length * length).fill(BigInt(this.#ids.eos));
      chunk.forEach((s, r) => s.forEach((id, p) => { ids[r * length + p] = BigInt(id); }));
      const out = await this.#asr.model.forward({
        encoder_outputs: chunk.length === 1 ? encoder : cat(chunk.map(() => encoder), 0),
        decoder_input_ids: new Tensor('int64', ids, [chunk.length, length]),
      });
      const logits = /** @type {Float32Array} */ (out.logits.data);
      const vocab = out.logits.dims[2];
      chunk.forEach((s, r) => {
        let sum = 0, n = 0;
        for (let p = HEAD - 1; p < s.length - (whole ? 1 : 2); p++) { // position p predicts token p + 1
          const row = logits.subarray((r * length + p) * vocab, (r * length + p + 1) * vocab);
          sum += row[s[p + 1]] - logSumExp(row);
          n++;
        }
        scores.push(n ? sum / n : -Infinity);
      });
    }
    return scores;
  }

  /**
   * Did this clip start with one of the wake phrases? Two kinds of evidence: the free transcript sounds like the
   * phrase, or the phrase itself explains the audio about as well as the free transcript does. The second one rescues
   * phrases the small model misspells. No command prompt is used here, because a prompt with "Wake up." in it would
   * make the model hear exactly that in noise.
   */
  async checkWake(audio, phrases, limits = WAKE_LIMITS) {
    const startedAt = Date.now();
    const result = (heard, phrase = '', score = 0, text = '') => ({ heard, phrase, score: Number(score.toFixed(3)), text, endMs: 0, latencyMs: Date.now() - startedAt });
    const cleaned = preprocessPcm16k(audio, 16000);
    if (cleaned.pcm.length < 3200) return result(false);

    const usable = phrases.filter((p) => this.#ids.languages[`<|${p.lang}|>`] !== undefined);
    const encoded = await this.#encode(cleaned.pcm);
    const { language, noSpeech } = await this.#detect(encoded.encoder, this.#known(usable.map((p) => p.lang)), { nonEnglishBias: 1.0 });
    if (noSpeech != null && noSpeech > limits.noSpeech) return result(false);

    const { text } = await this.#decode(encoded, language, { task: this.#ids.transcribe, maxTokens: 20 });
    const matches = usable.map((p) => ({ ...p, similarity: openingSimilarity(text, p.text) })).sort((a, b) => b.similarity - a.similarity);
    if (!matches.length || !text) return result(false, '', 0, text);
    if (matches[0].similarity >= limits.similarity) return result(true, matches[0].text, matches[0].similarity, text);

    const close = matches.filter((m) => m.similarity >= limits.weakSimilarity).slice(0, 3);
    if (!close.length) return result(false, matches[0].text, matches[0].similarity, text);
    const spoken = close.flatMap((m) => {
      const phrase = m.text[0].toUpperCase() + m.text.slice(1);
      return [{ ...m, text: phrase }, { ...m, text: phrase.replace(' ', ', ') }];
    });
    const opening = text.split(/\s+/).slice(0, 4).join(' ');
    const [free, ...scores] = await this.#score(encoded.encoder, [{ text: opening, lang: language }, ...spoken], false);
    const best = scores.indexOf(Math.max(...scores));
    return result(scores[best] >= limits.minScore && free - scores[best] <= limits.maxGap, spoken[best].text, scores[best], text);
  }
}

// Typical commands per language, given to Whisper as "previous text". Keep them short: a long prompt slows
// every decode step and makes Whisper more likely to repeat prompt words on noise. The last phrase is the one it repeats
// most, so that one has to be harmless.
const COMMAND_PROMPTS = {
  sl: 'Zbudi se. Pojdi spat. Odpri Chrome. Zapri zavihek. Klikni na prvo povezavo. Pomakni dol. Poišči recepte. Koliko je ura?',
  en: 'Wake up. Go to sleep. Open Chrome. Close tab. Click the first link. Scroll down. Search for recipes. What time is it?',
};

function buildPrompt(mode, lang, autoCodes) {
  if (mode === 'none') return '';
  if (mode === 'bi') {
    return [...new Set([lang, ...autoCodes])].map((c) => COMMAND_PROMPTS[c]).filter(Boolean).join(' ');
  }
  return COMMAND_PROMPTS[lang] || '';
}

function repeatsPrompt(text, lang) {
  const plain = (s) => s.toLowerCase().replace(/[^\p{L}\p{N} ]/gu, '').trim();
  const said = plain(text);
  return said !== '' && (COMMAND_PROMPTS[lang] || '').split(/[.?!]/).some((phrase) => plain(phrase).startsWith(said));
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
 *   steps 1-3 -> the language, task and "no timestamps" tokens are forced
 *   step 4    -> no immediate end of text
 *   later     -> end of text as soon as the output starts looping
 * Text steps record the log-probability of the (greedy) choice for a confidence score.
 */
class DecoderControl extends LogitsProcessor {
  constructor(forced, eosId, prefixLength) {
    super();
    this.forced = forced;
    this.eosId = Number(Array.isArray(eosId) ? eosId[0] : eosId);
    this.prefixLength = prefixLength;
    this.textLogprobs = [];
  }

  _call(inputIds, logits) {
    for (let i = 0; i < inputIds.length; i++) {
      const step = inputIds[i].length - this.prefixLength + 1;
      const data = /** @type {Float32Array} */ (logits[i].data);
      if (step <= this.forced.length) { forceToken(data, this.forced[step - 1]); continue; }
      const textStep = step - this.forced.length;
      if (textStep === 1) data[this.eosId] = -Infinity;
      if (textStep > 3 && isLooping(inputIds[i], this.prefixLength + this.forced.length)) { forceToken(data, this.eosId); continue; }
      let max = -Infinity;
      for (let t = 0; t < data.length; t++) if (data[t] > max) max = data[t];
      this.textLogprobs.push(max - logSumExp(data));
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
async function whisperFeatures(asr, pcm) {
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
