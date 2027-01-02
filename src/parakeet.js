import fs from 'node:fs/promises';
import path from 'node:path';
import ort from 'onnxruntime-node';
import { MODELS_DIR } from './paths.js';
import { downloadFile } from './download.js';
import { nemoFeatures } from './mel.js';
import { sessionOptions, whenUnlocked } from './session.js';

const REPO = 'https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx/resolve/main';
const FOLDER = path.join(MODELS_DIR, 'parakeet-tdt-0.6b-v3');
// Approximate sizes, for one progress bar over all files.
const FILES = [
  ['vocab.txt', 1],
  ['decoder_joint-model.int8.onnx', 19],
  ['encoder-model.int8.onnx', 652],
];
const MAX_TOKENS_PER_STEP = 10;

/**
 * NVIDIA Parakeet TDT 0.6B v3: 25 European languages with punctuation and capitals, language detected by itself.
 * A transducer writes only what it hears, so unlike Whisper it does not invent sentences in silence.
 */
export class Parakeet {
  #encoder; #decoder; #vocab; #blank; #allowed = new Map();

  /** @param {(phase: 'downloading'|'loading', percent: number) => void} onStatus */
  static async load(threads, onStatus = () => {}) {
    const totalMb = FILES.reduce((sum, [, mb]) => sum + mb, 0);
    let doneMb = 0;
    for (const [name, mb] of FILES) {
      await downloadFile(`${REPO}/${name}`, path.join(FOLDER, name), (received, total) => {
        onStatus('downloading', Math.min(99, Math.round(((doneMb + (total > 0 ? received / total : 0) * mb) / totalMb) * 100)));
      });
      doneMb += mb;
    }
    onStatus('loading', 100);

    const options = { executionProviders: ['cpu'], ...sessionOptions(threads), graphOptimizationLevel: 'all' };
    const model = new Parakeet();
    model.#vocab = parseVocabulary(await fs.readFile(path.join(FOLDER, 'vocab.txt'), 'utf8'));
    model.#blank = model.#vocab.indexOf('<blk>');
    model.#encoder = await whenUnlocked(() => ort.InferenceSession.create(path.join(FOLDER, 'encoder-model.int8.onnx'), options));
    // One tiny step per 80 ms of audio: more threads only add overhead.
    model.#decoder = await whenUnlocked(() => ort.InferenceSession.create(path.join(FOLDER, 'decoder_joint-model.int8.onnx'), { ...options, intraOpNumThreads: 1 }));
    return model;
  }

  /** @param {string[]} languages the languages the user speaks; the text only uses letters of these */
  async transcribe(pcm, languages = []) {
    const mel = nemoFeatures(pcm);
    const encoded = await this.#encoder.run({
      audio_signal: new ort.Tensor('float32', mel.data, [1, mel.bands, mel.frames]),
      length: new ort.Tensor('int64', BigInt64Array.from([BigInt(mel.validFrames)]), [1]),
    });
    const [, size, maxFrames] = encoded.outputs.dims;
    const frames = Math.min(Number(encoded.encoded_lengths.data[0]), maxFrames);
    const step = (frame, target, state) => this.#step(encoded.outputs.data, size, maxFrames, frame, target, state);
    const key = [...languages].sort().join();
    if (!this.#allowed.has(key)) this.#allowed.set(key, allowedTokens(this.#vocab, languages));
    const tokens = await decodeTdt(frames, this.#vocab.length, this.#blank, step, this.#allowed.get(key));
    return detokenize(tokens, this.#vocab);
  }

  async #step(data, size, maxFrames, frame, target, state) {
    const column = new Float32Array(size);
    for (let i = 0; i < size; i++) column[i] = data[i * maxFrames + frame];
    const zeros = () => new ort.Tensor('float32', new Float32Array(2 * 640), [2, 1, 640]);
    const out = await this.#decoder.run({
      encoder_outputs: new ort.Tensor('float32', column, [1, size, 1]),
      targets: new ort.Tensor('int32', Int32Array.from([target]), [1, 1]),
      target_length: new ort.Tensor('int32', Int32Array.from([1]), [1]),
      input_states_1: state?.[0] ?? zeros(),
      input_states_2: state?.[1] ?? zeros(),
    });
    return { scores: out.outputs.data, state: [out.output_states_1, out.output_states_2] };
  }

  async dispose() {
    await this.#encoder?.release();
    await this.#decoder?.release();
  }
}

/**
 * Greedy token-and-duration decoding. Each step gives the next token and how many frames to skip, which is why this
 * model is fast. The decoder state only advances when a real token was written.
 */
export async function decodeTdt(frames, vocabSize, blank, step, allowed = null) {
  const tokens = [];
  let state = null;
  let emitted = 0;
  for (let t = 0; t < frames;) {
    const { scores, state: next } = await step(t, tokens.length ? tokens[tokens.length - 1] : blank, state);
    const token = argmax(scores, 0, vocabSize, allowed);
    const skip = argmax(scores, vocabSize, scores.length) - vocabSize;
    if (token !== blank) {
      tokens.push(token);
      state = next;
      emitted++;
    }
    if (skip > 0 || token === blank || emitted >= MAX_TOKENS_PER_STEP) {
      t += skip || 1;
      emitted = 0;
    }
  }
  return tokens;
}

function argmax(values, from, to, allowed = null) {
  let best = -1;
  for (let i = from; i < to; i++) if ((!allowed || allowed[i]) && (best < 0 || values[i] > values[best])) best = i;
  return best;
}

// Letters beyond a-z. In two or three words the model cannot tell close languages apart: "Pokaži številke" came out
// in Polish, Ukrainian or Russian spelling. Leaving out letters nobody here uses keeps it in the right language.
const LETTERS = {
  en: '', sl: 'čšž', hr: 'čćđšž', cs: 'áčďéěíňóřšťúůýž', sk: 'áäčďéíĺľňóôŕšťúýž', pl: 'ąćęłńóśźż', de: 'äöüß', fr: 'àâæçéèêëîïôœùûüÿ',
  es: 'áéíñóúü¿¡', it: 'àèéìíîòóùú', pt: 'àáâãçéêíóôõúü', nl: 'áéëíïóöúü', sv: 'åäöé', da: 'æøåé', fi: 'äöå', et: 'äõöüšž', lv: 'āčēģīķļņšūž',
  lt: 'ąčęėįšųūž', hu: 'áéíóöőúüű', ro: 'ăâîșşțţ', mt: 'ċġħżàèìòù', bg: 'абвгдежзийклмнопрстуфхцчшщъьюя', ru: 'абвгдеёжзийклмнопрстуфхцчшщъыьэюя',
  uk: 'абвгґдеєжзиіїйклмнопрстуфхцчшщьюя’', el: 'αάβγδεέζηήθιίϊΐκλμνξοόπρσςτυύϋΰφχψωώ',
};
const CYRILLIC_OR_GREEK = new Set(['bg', 'ru', 'uk', 'el']);

/** Which entries of the vocabulary these languages can use, or null when one of them is unknown. */
export function allowedTokens(vocab, languages) {
  if (!languages.length || languages.some((l) => LETTERS[l] === undefined)) return null;
  const extra = new Set(languages.flatMap((l) => [...LETTERS[l]]));
  const latin = languages.some((l) => !CYRILLIC_OR_GREEK.has(l));
  return Uint8Array.from(vocab, (token) => Number(/^<.*>$/.test(token ?? '') || [...(token ?? '').toLowerCase()].every((ch) =>
    !/\p{L}/u.test(ch) || (/[a-z]/.test(ch) ? latin : extra.has(ch)))));
}

/** Lines of "token index"; the index is the position, and "▁" marks the start of a word. */
export function parseVocabulary(text) {
  const vocab = [];
  for (const line of text.split(/\r?\n/)) {
    const at = line.lastIndexOf(' ');
    if (at > 0) vocab[Number(line.slice(at + 1))] = line.slice(0, at);
  }
  return vocab;
}

export function detokenize(tokens, vocab) {
  return tokens.map((id) => vocab[id] ?? '')
    .filter((t) => !/^<.*>$/.test(t))
    .join('').replaceAll('▁', ' ').replace(/\s+([.,!?;:])/g, '$1').trim();
}
