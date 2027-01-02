import test from 'node:test';
import assert from 'node:assert/strict';
import { whenUnlocked } from '../../src/session.js';

const locked = () => new Error('Load model from C:\\models\\model.onnx failed:system error number 13');

test('waits for a file that the antivirus is still scanning', async () => {
  let tries = 0;
  assert.equal(await whenUnlocked(async () => { if (++tries < 3) throw locked(); return 'loaded'; }, [1, 1, 1]), 'loaded');
  assert.equal(tries, 3);
});

test('gives up in the end, and does not repeat other errors', async () => {
  let tries = 0;
  await assert.rejects(whenUnlocked(async () => { tries++; throw locked(); }, [1, 1]), /number 13/);
  assert.equal(tries, 3);
  tries = 0;
  await assert.rejects(whenUnlocked(async () => { tries++; throw new Error('out of memory'); }, [1, 1]), /out of memory/);
  assert.equal(tries, 1);
});
