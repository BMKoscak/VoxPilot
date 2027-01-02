import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import { WakeDetector } from '../../src/wake.js';

// Synthetic voices (Piper libritts_r and artur) that the detector was not trained on.
const clip = async (name) => {
  const raw = await fs.readFile(new URL(`./fixtures/${name}.pcm`, import.meta.url));
  return Float32Array.from({ length: raw.length / 2 }, (_, i) => raw.readInt16LE(i * 2) / 32768);
};
const phrases = ['hey pilot', 'zbudi se'];
const detector = await WakeDetector.load();

test('hears the wake phrase and finds where the command starts', async () => {
  const r = await detector.check(await clip('hey-pilot-open-chrome'), phrases);
  assert.equal(r.heard, true);
  assert.equal(r.phrase, 'hey pilot');
  assert.ok(r.endMs > 900 && r.endMs < 1500, `end at ${r.endMs} ms`);
});

test('hears the Slovenian wake phrase', async () => {
  assert.equal((await detector.check(await clip('zbudi-se'), phrases)).phrase, 'zbudi se');
});

test('only reacts to the phrases that are turned on', async () => {
  assert.equal((await detector.check(await clip('zbudi-se'), ['hey pilot'])).heard, false);
  assert.deepEqual(detector.known(['Hej Pilot', 'Wake up!', 'moj računalnik']).map((k) => k.index), [0, 2]);
});

test('sleeps through talk, silence and noise', async () => {
  assert.equal((await detector.check(await clip('talk'), phrases)).heard, false);
  assert.equal((await detector.check(new Float32Array(32000), phrases)).heard, false);
  let seed = 1;
  const noise = Float32Array.from({ length: 32000 }, () => { seed = (seed * 16807) % 2147483647; return (seed / 2147483647 - 0.5) * 0.2; });
  assert.equal((await detector.check(noise, phrases)).heard, false);
});
