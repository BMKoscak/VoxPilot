/**
 * Log-mel features exactly as NVIDIA NeMo computes them for Parakeet: pre-emphasis 0.97, 25 ms Hann window,
 * 10 ms hop, 512-point FFT, 128 Slaney mel bands, log, and per-band mean/variance normalisation.
 */
const SAMPLE_RATE = 16000;
const N_FFT = 512;
const WIN = 400;
const HOP = 160;
const PREEMPHASIS = 0.97;
const LOG_GUARD = 2 ** -24;

function slaneyMel(bands) {
  const hzToMel = (f) => (f < 1000 ? (3 * f) / 200 : 15 + (Math.log(f / 1000) * 27) / Math.log(6.4));
  const melToHz = (m) => (m < 15 ? (200 * m) / 3 : 1000 * Math.exp(((m - 15) * Math.log(6.4)) / 27));
  const bins = N_FFT / 2 + 1;
  const top = hzToMel(SAMPLE_RATE / 2);
  const edges = Array.from({ length: bands + 2 }, (_, i) => melToHz((top * i) / (bands + 1)));
  const filters = [];
  for (let b = 0; b < bands; b++) {
    const [lo, mid, hi] = [edges[b], edges[b + 1], edges[b + 2]];
    const norm = 2 / (hi - lo);
    const weights = new Float64Array(bins);
    let first = bins, last = -1;
    for (let k = 0; k < bins; k++) {
      const f = (k * SAMPLE_RATE) / N_FFT;
      const w = Math.max(0, Math.min((f - lo) / (mid - lo), (hi - f) / (hi - mid))) * norm;
      if (w > 0) { weights[k] = w; first = Math.min(first, k); last = k; }
    }
    filters.push({ weights, first, last });
  }
  return filters;
}

/** In-place radix-2 FFT of a 512-point complex signal. */
function fft(re, im) {
  const n = re.length;
  for (let i = 1, j = 0; i < n; i++) {
    let bit = n >> 1;
    for (; j & bit; bit >>= 1) j ^= bit;
    j ^= bit;
    if (i < j) { [re[i], re[j]] = [re[j], re[i]]; [im[i], im[j]] = [im[j], im[i]]; }
  }
  for (let len = 2; len <= n; len <<= 1) {
    const half = len >> 1;
    const step = N_FFT / len;
    for (let i = 0; i < n; i += len) {
      for (let k = 0; k < half; k++) {
        const c = COS[k * step], s = SIN[k * step];
        const a = i + k, b = a + half;
        const tr = re[b] * c - im[b] * s, ti = re[b] * s + im[b] * c;
        re[b] = re[a] - tr; im[b] = im[a] - ti;
        re[a] += tr; im[a] += ti;
      }
    }
  }
}

const COS = Float64Array.from({ length: N_FFT / 2 }, (_, i) => Math.cos((-2 * Math.PI * i) / N_FFT));
const SIN = Float64Array.from({ length: N_FFT / 2 }, (_, i) => Math.sin((-2 * Math.PI * i) / N_FFT));
const WINDOW = Float64Array.from({ length: WIN }, (_, i) => 0.5 - 0.5 * Math.cos((2 * Math.PI * i) / (WIN - 1)));
const filterCache = new Map();

/**
 * @param {Float32Array} pcm 16 kHz mono
 * @returns {{ data: Float32Array, bands: number, frames: number, validFrames: number }} bands × frames, row per band
 */
export function nemoFeatures(pcm, bands = 128) {
  if (!filterCache.has(bands)) filterCache.set(bands, slaneyMel(bands));
  const filters = filterCache.get(bands);
  const signal = new Float64Array(pcm.length + N_FFT);
  const offset = N_FFT / 2;
  for (let i = 0; i < pcm.length; i++) signal[offset + i] = pcm[i] - (i > 0 ? PREEMPHASIS * pcm[i - 1] : 0);

  const frames = Math.floor(pcm.length / HOP) + 1;
  const validFrames = Math.max(1, Math.floor(pcm.length / HOP));
  const data = new Float32Array(bands * frames);
  const re = new Float64Array(N_FFT), im = new Float64Array(N_FFT);
  const pad = (N_FFT - WIN) / 2;
  const power = new Float64Array(N_FFT / 2 + 1);

  for (let t = 0; t < validFrames; t++) {
    re.fill(0); im.fill(0);
    for (let i = 0; i < WIN; i++) re[pad + i] = signal[t * HOP + pad + i] * WINDOW[i];
    fft(re, im);
    for (let k = 0; k < power.length; k++) power[k] = re[k] * re[k] + im[k] * im[k];
    for (let b = 0; b < bands; b++) {
      const { weights, first, last } = filters[b];
      let sum = 0;
      for (let k = first; k <= last; k++) sum += weights[k] * power[k];
      data[b * frames + t] = Math.log(sum + LOG_GUARD);
    }
  }

  for (let b = 0; b < bands; b++) {
    const row = data.subarray(b * frames, b * frames + validFrames);
    let mean = 0;
    for (const v of row) mean += v;
    mean /= validFrames;
    let variance = 0;
    for (const v of row) variance += (v - mean) ** 2;
    const std = Math.sqrt(variance / Math.max(1, validFrames - 1)) + 1e-5;
    for (let t = 0; t < validFrames; t++) row[t] = (row[t] - mean) / std;
  }
  return { data, bands, frames, validFrames };
}
