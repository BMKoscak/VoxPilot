import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { nemoFeatures } from '../../src/mel.js';
import { decodeTdt, detokenize, parseVocabulary } from '../../src/parakeet.js';

test('features match the NeMo reference', () => {
  const expected = JSON.parse(fs.readFileSync(new URL('./fixtures/nemo-mel.json', import.meta.url)));
  const n = 16000;
  const pcm = Float32Array.from({ length: n }, (_, i) => {
    const t = i / 16000;
    return 0.4 * Math.sin(2 * Math.PI * (200 * t + 900 * t * t)) + 0.1 * Math.sin(2 * Math.PI * 3100 * t);
  });
  const mel = nemoFeatures(pcm);
  assert.equal(mel.frames, expected.frames);
  assert.equal(mel.validFrames, expected.valid);
  let worst = 0;
  for (const [band, frame, value] of expected.cells) worst = Math.max(worst, Math.abs(mel.data[band * mel.frames + frame] - value));
  assert.ok(worst < 0.02, `largest difference ${worst}`);
});

test('the decoder skips frames and only moves its state on real tokens', async () => {
  // Vocabulary of 4 with blank 3, then 3 durations (0, 1, 2).
  const say = (token, skip) => { const s = new Float32Array(7); s[token] = 9; s[4 + skip] = 9; return s; };
  const script = { '0:3': say(0, 0), '0:0': say(1, 2), '2:1': say(3, 1), '3:1': say(2, 1) };
  const states = [];
  const tokens = await decodeTdt(4, 4, 3, async (frame, previous, state) => {
    states.push(state);
    return { scores: script[`${frame}:${previous}`], state: `after ${frame}:${previous}` };
  });
  assert.deepEqual(tokens, [0, 1, 2]);
  assert.deepEqual(states, [null, 'after 0:3', 'after 0:0', 'after 0:0']);
});

test('a decoder that never moves on still ends', async () => {
  const stuck = new Float32Array(7); stuck[1] = 9; stuck[4] = 9;
  const tokens = await decodeTdt(3, 4, 3, async () => ({ scores: stuck, state: null }));
  assert.equal(tokens.length, 30);
});

test('tokens become text', () => {
  const vocab = parseVocabulary('<unk> 0\n▁Odpri 1\n▁be 2\nležnico 3\n. 4\n<blk> 5\n');
  assert.equal(vocab.indexOf('<blk>'), 5);
  assert.equal(detokenize([1, 2, 3, 4], vocab), 'Odpri beležnico.');
});
