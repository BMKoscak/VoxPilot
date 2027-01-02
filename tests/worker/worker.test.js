import test from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import readline from 'node:readline';
import { fileURLToPath } from 'node:url';

test('the worker answers requests and ends with the app', async () => {
  const worker = spawn(process.execPath, [fileURLToPath(new URL('../../src/worker.js', import.meta.url))], { stdio: ['pipe', 'pipe', 'inherit'] });
  const lines = readline.createInterface({ input: worker.stdout })[Symbol.asyncIterator]();
  const next = async () => JSON.parse((await lines.next()).value);

  assert.equal((await next()).event, 'ready');
  worker.stdin.write('not json\n{"id":"1","cmd":"constructor"}\n{"id":"2","cmd":"score_candidates","phrases":[]}\n{"id":"3","cmd":"unload_model"}\n');
  const answers = [await next(), await next(), await next()].sort((a, b) => a.id - b.id);
  assert.deepEqual(answers.map((a) => [a.id, a.ok]), [['1', false], ['2', false], ['3', true]]);

  const exited = new Promise((resolve) => worker.on('exit', resolve));
  worker.stdin.end();
  assert.equal(await exited, 0);
});
