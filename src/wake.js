import fs from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import ort from 'onnxruntime-node';
import { soundKey } from './phonetic.js';

const FOLDER = path.join(path.dirname(fileURLToPath(import.meta.url)), 'wake');
const RATE = 16000;
const LEAD = 19200;       // silence in front, so a phrase right at the start still fills a whole window
const TAIL = 4800;
const OPENING = 41600;    // 2.6 s: what the app sends
const LATEST = 33600;     // 2.1 s: the phrase has to come first
const MEL = 32, MEL_FRAMES = 76, MEL_STEP = 8, EMBEDDING = 96;

/** Other ways to write the same thing in Settings. */
const SPELLINGS = { 'hej pilot': 'hey pilot', 'hej pajlot': 'hey pilot', 'hi pilot': 'hey pilot' };

/**
 * Listens for "Hey Pilot", "Zbudi se" and "Wake up". Google's small speech embedding network turns sound into a
 * description every 80 ms, and a tiny classifier trained for these phrases (scripts/wake-training) reads the last
 * second and a half of it. Several times cheaper than asking Whisper, and it understands accents better.
 */
export class WakeDetector {
  #mel; #embedding; #net;

  static async load() {
    const options = { executionProviders: ['cpu'], intraOpNumThreads: 1, interOpNumThreads: 1 };
    const detector = new WakeDetector();
    detector.#mel = await ort.InferenceSession.create(path.join(FOLDER, 'melspectrogram.onnx'), options);
    detector.#embedding = await ort.InferenceSession.create(path.join(FOLDER, 'embedding_model.onnx'), options);
    detector.#net = readNet(JSON.parse(await fs.readFile(path.join(FOLDER, 'phrases.json'), 'utf8')));
    return detector;
  }

  async dispose() {
    await this.#mel?.release();
    await this.#embedding?.release();
  }

  /** Which of these phrases the detector was trained for, as { index, phrase }. */
  known(phrases) {
    return phrases.flatMap((phrase) => {
      const index = this.#net.phrases.findIndex((p) => soundKey(p) === soundKey(SPELLINGS[phrase.trim().toLowerCase()] ?? phrase));
      return index < 0 ? [] : [{ index, phrase }];
    });
  }

  /**
   * @param {Float32Array} audio 16 kHz mono
   * @param {string[]} phrases
   * @returns {Promise<{ heard: boolean, phrase: string, score: number, endMs: number }>} endMs: where a command after it starts
   */
  async check(audio, phrases) {
    const wanted = this.known(phrases);
    const nothing = { heard: false, phrase: '', score: 0, endMs: 0 };
    if (!wanted.length || audio.length < RATE / 5) return nothing;

    const { data, count } = await this.#describe(audio);
    const { frames, mean, scale, layers } = this.#net;
    const endOf = (window) => (MEL_FRAMES + MEL_STEP * (window + frames - 1)) * 160 + 240 - LEAD;
    const scores = [];
    for (let end = frames; end <= count && endOf(end - frames) <= LATEST; end++) {
      let x = new Float32Array(frames * EMBEDDING);
      const from = (end - frames) * EMBEDDING;
      for (let i = 0; i < x.length; i++) x[i] = Math.max(-6, Math.min(6, (data[from + i] - mean[i]) / scale[i]));
      layers.forEach((layer, l) => { x = dense(x, layer, l < layers.length - 1); });
      scores.push(softmax(x));
    }

    let best = nothing, at = -1;
    scores.forEach((s, i) => {
      for (const { index, phrase } of wanted) {
        // Two windows in a row: a single spike is usually a coincidence.
        const score = (s[index + 1] + Math.max(scores[i - 1]?.[index + 1] ?? 0, scores[i + 1]?.[index + 1] ?? 0)) / 2;
        // "Hey Pilot" on its own, or with a short command, is almost always meant. In the middle of longer talk the
        // detector has to be surer. A cut-off clip (the full 2.6 s) is the beginning of something longer.
        const heard = score >= (audio.length >= OPENING ? this.#net.strict : this.#net.relaxed)[index];
        if (Number(heard) > Number(best.heard) || (heard === best.heard && score > best.score)) { best = { heard, phrase, score, endMs: 0 }; at = i; }
      }
    });
    if (at < 0) return nothing;
    // It answers loudest about 0.1 s after the end of the phrase.
    return { ...best, score: Number(best.score.toFixed(3)), endMs: Math.max(0, Math.round((endOf(at) - 1600) / RATE * 1000)) };
  }

  async #describe(audio) {
    const clip = audio.subarray(0, OPENING);
    let mean = 0, peak = 0;
    for (const v of clip) mean += v / clip.length;
    for (const v of clip) peak = Math.max(peak, Math.abs(v - mean));
    const gain = Math.min(20, 0.6 / (peak + 1e-9)) * 32767;
    const padded = new Float32Array(LEAD + clip.length + TAIL);
    for (let i = 0; i < clip.length; i++) padded[LEAD + i] = (clip[i] - mean) * gain;

    const mel = Object.values(await this.#mel.run({ input: new ort.Tensor('float32', padded, [1, padded.length]) }))[0].data;
    const count = Math.floor((mel.length / MEL - MEL_FRAMES) / MEL_STEP) + 1;
    const size = MEL_FRAMES * MEL;
    const windows = new Float32Array(count * size);
    for (let w = 0; w < count; w++)
      for (let i = 0; i < size; i++) windows[w * size + i] = mel[w * MEL_STEP * MEL + i] / 10 + 2;
    const out = await this.#embedding.run({ input_1: new ort.Tensor('float32', windows, [count, MEL_FRAMES, MEL, 1]) });
    return { data: Object.values(out)[0].data, count };
  }
}

function readNet(json) {
  const floats = (base64) => { const b = Buffer.from(base64, 'base64'); return new Float32Array(b.buffer.slice(b.byteOffset, b.byteOffset + b.length)); };
  return {
    phrases: json.phrases, relaxed: json.relaxed, strict: json.strict, frames: json.frames, mean: floats(json.mean), scale: floats(json.scale),
    layers: json.layers.map((l) => ({ inputs: l.inputs, outputs: l.outputs, weights: floats(l.weights), bias: floats(l.bias) })),
  };
}

function dense(x, { inputs, outputs, weights, bias }, relu) {
  const y = Float32Array.from(bias);
  for (let i = 0; i < inputs; i++) {
    const v = x[i];
    if (v === 0) continue;
    for (let o = 0; o < outputs; o++) y[o] += v * weights[i * outputs + o];
  }
  if (relu) for (let o = 0; o < outputs; o++) if (y[o] < 0) y[o] = 0;
  return y;
}

function softmax(x) {
  const max = Math.max(...x);
  const e = Array.from(x, (v) => Math.exp(v - max));
  const sum = e.reduce((a, b) => a + b, 0);
  return e.map((v) => v / sum);
}
