import assert from 'node:assert/strict';
import { createVoxPilotApp } from '../src/server.js';

async function runTests() {
  console.log('1. Starting VoxPilot server & native WinBridge...');
  const app = await createVoxPilotApp({ port: 0 });

  try {
    console.log(`   Server listening on ${app.url}`);

    // Test 1: Full state & WinBridge telemetry
    const stateRes = await fetch(`${app.url}/api/state`);
    const state = await stateRes.json();
    assert.equal(state.ok, true, 'State endpoint must succeed');
    assert.ok(state.models.length >= 4, 'Must expose 4 local recognition engines');
    assert.ok(state.languages.length >= 25, 'Must expose multilingual options');
    assert.ok(state.voices.length >= 6, 'Must expose 6 built-in custom talkback personas');
    assert.ok(state.system.totalRamMb > 0, 'WinBridge must report Windows physical RAM');
    console.log(`   System RAM detected: ${state.system.totalRamMb} MB | App RSS: ${state.system.appProcessRamMb} MB | Installed SAPI voices: ${state.installedSystemVoices.length}`);

    // Test 2: Open Windows enumeration
    const winRes = await fetch(`${app.url}/api/windows`);
    const winData = await winRes.json();
    assert.equal(winData.ok, true);
    assert.ok(Array.isArray(winData.windows), 'Windows list must be an array');
    console.log(`   Enumerated ${winData.windows.length} visible Windows desktop windows`);

    // Test 3: Custom Talkback Voice WAV synthesis + DSP payload
    const ttsRes = await fetch(`${app.url}/api/talkback/test`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        text: 'Open calculator',
        voice: state.voices.find((v) => v.id === 'cyber')
      })
    });
    const ttsData = await ttsRes.json();
    assert.equal(ttsData.ok, true, 'Talkback synthesis must succeed');
    assert.ok(ttsData.talkback?.audioUrl, 'Talkback must return WAV URL');

    const wavRes = await fetch(`${app.url}${ttsData.talkback.audioUrl}`);
    const wavBuf = Buffer.from(await wavRes.arrayBuffer());
    assert.equal(wavBuf.toString('ascii', 0, 4), 'RIFF', 'Generated talkback audio must be valid RIFF WAV');
    assert.ok(wavBuf.length > 1000, 'Generated WAV must contain audio samples');
    console.log(`   Synthesized talkback WAV (${wavBuf.length} bytes) verified`);

    // Test 4: Safe Preview Mode multilingual command parsing
    await fetch(`${app.url}/api/config`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ operatingMode: 'preview', talkbackEnabled: false })
    });

    const multilingualSamples = [
      'open notepad',
      'abrir calculadora',
      'fenster links',
      'odpri beležnico',
      'громче',
      'click zone 5'
    ];
    for (const phrase of multilingualSamples) {
      const r = await fetch(`${app.url}/api/command/run`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ text: phrase })
      });
      const d = await r.json();
      assert.equal(d.entry?.matched, true, `Phrase "${phrase}" should match an OS command`);
      console.log(`   Multilingual intent OK: "${phrase}" -> ${d.entry.summary}`);
    }

    // Test 5: Preload quantized Whisper Tiny into local ./models cache & run real E2E speech recognition
    console.log('   Warming up local quantized Whisper Tiny model (Xenova/whisper-tiny q8)...');
    await app.speech.ensureModel('whisper-tiny', true);
    await fetch(`${app.url}/api/config`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ operatingMode: 'preview', talkbackEnabled: false })
    });
    const trRes = await fetch(`${app.url}/api/transcribe?format=wav`, {
      method: 'POST',
      headers: { 'Content-Type': 'audio/wav' },
      body: wavBuf
    });
    const trData = await trRes.json();
    assert.equal(trData.ok, true, 'Whisper transcription endpoint must succeed');
    assert.ok((trData.stt?.text || '').toLowerCase().includes('open') || (trData.stt?.text || '').toLowerCase().includes('calculator'), `Expected Whisper to recognize speech, got: "${trData.stt?.text}"`);
    console.log(`   Whisper E2E transcription on synthesized WAV: "${trData.stt?.text}" (${trData.stt?.latencyMs} ms)`);

    // Restore default command mode + talkback enabled for user launch
    await fetch(`${app.url}/api/config`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ operatingMode: 'command', talkbackEnabled: true })
    });

    console.log('ALL SELF-TESTS PASSED!');
  } finally {
    await app.close();
  }
}

runTests().catch((err) => {
  console.error('SELF-TEST FAILED:', err);
  process.exit(1);
});
