import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { downloadFile } from '../../src/download.js';

const body = Buffer.from(Array.from({ length: 200000 }, (_, i) => i % 251));

async function serve(handler, run) {
  const server = http.createServer(handler);
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'voxpilot-'));
  try { await run(`http://127.0.0.1:${server.address().port}/model`, path.join(folder, 'model.onnx')); }
  finally { server.closeAllConnections(); server.close(); fs.rmSync(folder, { recursive: true }); }
}

test('continues after the connection breaks', async () => {
  const ranges = [];
  await serve((req, res) => {
    const from = Number(/bytes=(\d+)-/.exec(req.headers.range || '')?.[1] || 0);
    ranges.push(from);
    res.writeHead(from ? 206 : 200, { 'content-length': body.length - from });
    if (from) { res.end(body.subarray(from)); return; }
    res.write(body.subarray(0, 90000), () => setTimeout(() => res.destroy(), 50));
  }, async (url, target) => {
    let last = 0;
    await downloadFile(url, target, (received) => { last = received; });
    assert.ok(fs.readFileSync(target).equals(body));
    assert.equal(last, body.length);
    assert.ok(!fs.existsSync(`${target}.part`));
  });
  assert.equal(ranges.length, 2);
  assert.ok(ranges[1] > 0, 'the second request resumes');
});

test('a missing file fails at once and leaves nothing behind', async () => {
  let requests = 0;
  await serve((req, res) => { requests++; res.writeHead(404); res.end(); }, async (url, target) => {
    await assert.rejects(downloadFile(url, target), /404/);
    assert.ok(!fs.existsSync(target));
  });
  assert.equal(requests, 1);
});
