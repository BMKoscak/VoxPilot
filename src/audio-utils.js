import fs from 'node:fs/promises';

/**
 * Cleans 16 kHz mono Float32 PCM audio for higher voice recognition accuracy
 * on budget / laptop microphones:
 *  1. Removes DC offset
 *  2. Applies 1st-order 75 Hz high-pass filter to cut fan/desk rumble
 *  3. Trims leading & trailing dead silence while keeping 140ms speech padding
 *  4. Peak-normalizes quiet voices up to 0.92 headroom
 */
export function preprocessPcm16k(inputFloat32, sampleRate = 16000) {
  const n = inputFloat32.length;
  if (n === 0) {
    return { pcm: new Float32Array(0), rms: 0, peak: 0, durationSec: 0 };
  }

  // 1. Compute DC offset
  let mean = 0;
  for (let i = 0; i < n; i++) mean += inputFloat32[i];
  mean /= n;

  // 2. High-pass filter (~75 Hz at 16 kHz) + DC removal
  const rc = 1.0 / (2.0 * Math.PI * 75.0);
  const dt = 1.0 / sampleRate;
  const alpha = rc / (rc + dt);

  const filtered = new Float32Array(n);
  let prevX = inputFloat32[0] - mean;
  let prevY = prevX;
  filtered[0] = prevY;

  let sumSq = 0;
  let peak = 0;
  for (let i = 1; i < n; i++) {
    const x = inputFloat32[i] - mean;
    const y = alpha * (prevY + x - prevX);
    prevX = x;
    prevY = y;
    filtered[i] = y;
    sumSq += y * y;
    const abs = Math.abs(y);
    if (abs > peak) peak = abs;
  }

  const rms = Math.sqrt(sumSq / n);
  if (peak < 0.004) {
    return { pcm: new Float32Array(0), rms, peak, durationSec: 0 };
  }

  // 3. Trim leading and trailing silence using short-window energy
  const win = Math.floor(sampleRate * 0.02); // 20 ms
  const threshold = Math.max(0.008, Math.min(0.035, rms * 0.32));
  let startIdx = 0;
  let endIdx = n;

  for (let i = 0; i + win < n; i += win) {
    let wSq = 0;
    for (let j = 0; j < win; j++) wSq += filtered[i + j] * filtered[i + j];
    if (Math.sqrt(wSq / win) >= threshold) {
      startIdx = Math.max(0, i - Math.floor(sampleRate * 0.14));
      break;
    }
  }

  for (let i = n - win; i >= startIdx; i -= win) {
    let wSq = 0;
    for (let j = 0; j < win; j++) wSq += filtered[i + j] * filtered[i + j];
    if (Math.sqrt(wSq / win) >= threshold) {
      endIdx = Math.min(n, i + win + Math.floor(sampleRate * 0.18));
      break;
    }
  }

  const trimmed = filtered.slice(startIdx, endIdx);

  // 4. Normalize peak to 0.92 if voice is quiet
  let trimmedPeak = 0;
  for (let i = 0; i < trimmed.length; i++) {
    const a = Math.abs(trimmed[i]);
    if (a > trimmedPeak) trimmedPeak = a;
  }

  if (trimmedPeak > 0.01 && trimmedPeak < 0.92) {
    const gain = Math.min(8.0, 0.92 / trimmedPeak);
    for (let i = 0; i < trimmed.length; i++) {
      trimmed[i] = Math.max(-1, Math.min(1, trimmed[i] * gain));
    }
  }

  return {
    pcm: trimmed,
    rms,
    peak: trimmedPeak,
    durationSec: Number((trimmed.length / sampleRate).toFixed(2))
  };
}

/**
 * Encodes 16kHz mono Float32Array PCM to a standard 16-bit RIFF WAV file
 * for Windows native offline SAPI speech recognition fallback.
 */
export async function writeWav16kMono(filePath, float32Pcm, sampleRate = 16000) {
  const numSamples = float32Pcm.length;
  const dataSize = numSamples * 2;
  const buffer = Buffer.alloc(44 + dataSize);

  buffer.write('RIFF', 0);
  buffer.writeUInt32LE(36 + dataSize, 4);
  buffer.write('WAVE', 8);
  buffer.write('fmt ', 12);
  buffer.writeUInt32LE(16, 16); // PCM chunk size
  buffer.writeUInt16LE(1, 20);  // PCM format = 1
  buffer.writeUInt16LE(1, 22);  // Mono = 1 channel
  buffer.writeUInt32LE(sampleRate, 24);
  buffer.writeUInt32LE(sampleRate * 2, 28); // Byte rate
  buffer.writeUInt16LE(2, 32);  // Block align
  buffer.writeUInt16LE(16, 34); // Bits per sample
  buffer.write('data', 36);
  buffer.writeUInt32LE(dataSize, 40);

  let offset = 44;
  for (let i = 0; i < numSamples; i++) {
    const s = Math.max(-1, Math.min(1, float32Pcm[i]));
    const int16 = s < 0 ? Math.round(s * 0x8000) : Math.round(s * 0x7fff);
    buffer.writeInt16LE(int16, offset);
    offset += 2;
  }

  await fs.writeFile(filePath, buffer);
}

/**
 * Decodes a 16-bit or 32-bit float mono/stereo PCM WAV buffer into 16kHz Float32Array
 * for self-testing and external WAV file uploads.
 */
export function decodeWavToFloat32(buf, targetRate = 16000) {
  if (buf.length < 44 || buf.toString('ascii', 0, 4) !== 'RIFF') {
    throw new Error('Invalid WAV header');
  }
  let pos = 12;
  let audioFormat = 1;
  let channels = 1;
  let sampleRate = 16000;
  let bitsPerSample = 16;
  let dataStart = -1;
  let dataLen = 0;

  while (pos + 8 <= buf.length) {
    const chunkId = buf.toString('ascii', pos, pos + 4);
    const chunkSize = buf.readUInt32LE(pos + 4);
    if (chunkId === 'fmt ') {
      audioFormat = buf.readUInt16LE(pos + 8);
      channels = buf.readUInt16LE(pos + 10);
      sampleRate = buf.readUInt32LE(pos + 12);
      bitsPerSample = buf.readUInt16LE(pos + 22);
    } else if (chunkId === 'data') {
      dataStart = pos + 8;
      dataLen = Math.min(chunkSize, buf.length - dataStart);
      break;
    }
    pos += 8 + chunkSize + (chunkSize % 2);
  }

  if (dataStart < 0) throw new Error('WAV data chunk not found');

  const bytesPerSample = bitsPerSample / 8;
  const frameCount = Math.floor(dataLen / (bytesPerSample * channels));
  const mono = new Float32Array(frameCount);

  for (let i = 0; i < frameCount; i++) {
    let sum = 0;
    for (let c = 0; c < channels; c++) {
      const off = dataStart + (i * channels + c) * bytesPerSample;
      if (audioFormat === 3 && bitsPerSample === 32) {
        sum += buf.readFloatLE(off);
      } else if (bitsPerSample === 16) {
        sum += buf.readInt16LE(off) / 32768.0;
      } else if (bitsPerSample === 8) {
        sum += (buf.readUInt8(off) - 128) / 128.0;
      }
    }
    mono[i] = sum / channels;
  }

  if (sampleRate === targetRate) return mono;

  // Linear resample to 16kHz
  const outLength = Math.max(1, Math.round((mono.length * targetRate) / sampleRate));
  const resampled = new Float32Array(outLength);
  const ratio = mono.length / outLength;
  for (let i = 0; i < outLength; i++) {
    const src = i * ratio;
    const i0 = Math.floor(src);
    const i1 = Math.min(mono.length - 1, i0 + 1);
    const frac = src - i0;
    resampled[i] = mono[i0] * (1 - frac) + mono[i1] * frac;
  }
  return resampled;
}
