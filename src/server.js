import http from 'node:http';
import fs from 'node:fs/promises';
import fsSync from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { spawn } from 'node:child_process';
import { fileURLToPath } from 'node:url';

import { WinBridge } from './bridge.js';
import { LocalSpeechEngine, SUPPORTED_LANGUAGES } from './speech-engine.js';
import { IntentEngine } from './intent-engine.js';
import { TalkbackStudio, DEFAULT_CUSTOM_VOICES } from './talkback-voices.js';
import { decodeWavToFloat32 } from './audio-utils.js';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const PROJECT_ROOT = path.resolve(__dirname, '..');
const PUBLIC_DIR = path.join(PROJECT_ROOT, 'public');
const DATA_DIR = path.join(PROJECT_ROOT, 'data');
const CONFIG_PATH = path.join(DATA_DIR, 'config.json');
const TTS_OUT_DIR = path.join(DATA_DIR, 'tts_cache');
const CUSTOM_CLIPS_DIR = path.join(DATA_DIR, 'voice_clips');

const DEFAULT_CONFIG = {
  modelId: 'whisper-tiny',
  ecoMode: true,
  language: 'auto',
  translateToEnglish: false,
  operatingMode: 'command', // 'command' | 'dictation' | 'preview'
  unmatchedAsDictation: false,
  talkbackEnabled: true,
  activeVoiceId: 'nova',
  vadSensitivity: 0.016,
  silenceHoldMs: 750,
  customVoices: [],
  customCommands: [
    {
      id: 'macro-workspace',
      phrase: 'coding workspace',
      actionType: 'launch_app',
      target: 'notepad',
      reply: 'Opening your workspace editor.',
      enabled: true
    },
    {
      id: 'macro-SystemCheck',
      phrase: 'system monitor',
      actionType: 'launch_app',
      target: 'task manager',
      reply: 'Launching Windows Task Manager.',
      enabled: true
    },
    {
      id: 'macro-signature',
      phrase: 'insert greeting',
      actionType: 'type_text',
      target: 'Best regards, ',
      pressEnter: false,
      reply: 'Inserted greeting.',
      enabled: true
    }
  ]
};

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.wav': 'audio/wav',
  '.webm': 'audio/webm',
  '.mp3': 'audio/mpeg'
};

export async function createVoxPilotApp(options = {}) {
  await fs.mkdir(DATA_DIR, { recursive: true });
  await fs.mkdir(TTS_OUT_DIR, { recursive: true });
  await fs.mkdir(CUSTOM_CLIPS_DIR, { recursive: true });

  let config = { ...DEFAULT_CONFIG };
  try {
    const raw = await fs.readFile(CONFIG_PATH, 'utf8');
    config = { ...DEFAULT_CONFIG, ...JSON.parse(raw) };
  } catch {
    await fs.writeFile(CONFIG_PATH, JSON.stringify(config, null, 2), 'utf8');
  }

  async function saveConfig() {
    await fs.writeFile(CONFIG_PATH, JSON.stringify(config, null, 2), 'utf8');
  }

  function getAllVoices() {
    return [...DEFAULT_CUSTOM_VOICES, ...(Array.isArray(config.customVoices) ? config.customVoices : [])];
  }

  function getActiveVoice() {
    const all = getAllVoices();
    return all.find((v) => v.id === config.activeVoiceId) || all[0];
  }

  const bridge = new WinBridge();
  await bridge.start();

  const speech = new LocalSpeechEngine(bridge);
  speech.activeModelId = config.modelId;

  const intents = new IntentEngine(bridge);
  const talkback = new TalkbackStudio(bridge);
  await talkback.init();

  const sseClients = new Set();
  const commandHistory = [];

  function broadcast(event, payload) {
    const msg = `event: ${event}\ndata: ${JSON.stringify(payload)}\n\n`;
    for (const res of sseClients) {
      try {
        res.write(msg);
      } catch {
        sseClients.delete(res);
      }
    }
  }

  speech.on('status', (st) => broadcast('model_status', st));
  bridge.on('hotkeys', (hk) => broadcast('hotkeys', hk));
  bridge.on('hotkey', async (action) => {
    if (action === 'stop_talkback') {
      await bridge.send('stop_speaking').catch(() => {});
    }
    broadcast('hotkey', { action, timestamp: Date.now() });
  });

  async function processRecognizedText(text, meta = {}) {
    const trimmed = (text || '').trim();
    if (!trimmed) {
      return { ok: true, empty: true };
    }

    const execResult = await intents.executeTranscript(trimmed, config);

    if (execResult.actionType === 'mode_change' && execResult.newMode) {
      config.operatingMode = execResult.newMode;
      await saveConfig();
      broadcast('config', config);
    }

    let talkbackAudio = null;
    if (config.talkbackEnabled) {
      const voice = getActiveVoice();
      const replyText = talkback.formatReplyText(execResult, voice, config.language);
      if (replyText) {
        try {
          talkbackAudio = await talkback.synthesize(replyText, voice, config.language, sseClients.size > 0);
        } catch (err) {
          talkbackAudio = { error: err.message, text: replyText };
        }
      }
    }

    const entry = {
      id: `${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
      timestamp: new Date().toISOString(),
      transcript: trimmed,
      engine: meta.engine || config.modelId,
      language: meta.language || config.language,
      latencyMs: meta.latencyMs || 0,
      matched: execResult.matched,
      actionType: execResult.actionType,
      summary: execResult.summary,
      talkback: talkbackAudio
    };

    commandHistory.unshift(entry);
    if (commandHistory.length > 80) commandHistory.length = 80;
    broadcast('activity', entry);

    return { ok: true, entry };
  }

  const server = http.createServer(async (req, res) => {
    try {
      const urlObj = new URL(req.url, `http://${req.headers.host || '127.0.0.1'}`);
      const pathname = urlObj.pathname;

      // SSE Live Event Bus
      if (req.method === 'GET' && pathname === '/api/events') {
        res.writeHead(200, {
          'Content-Type': 'text/event-stream',
          'Cache-Control': 'no-cache, no-transform',
          Connection: 'keep-alive'
        });
        res.write(`event: connected\ndata: ${JSON.stringify({ ok: true })}\n\n`);
        sseClients.add(res);
        req.on('close', () => sseClients.delete(res));
        return;
      }

      // Serve synthesized talkback WAVs
      if (req.method === 'GET' && pathname.startsWith('/api/tts-audio/')) {
        const file = path.basename(decodeURIComponent(pathname.slice('/api/tts-audio/'.length)));
        const full = path.join(TTS_OUT_DIR, file);
        const data = await fs.readFile(full);
        res.writeHead(200, { 'Content-Type': 'audio/wav', 'Cache-Control': 'no-store' });
        res.end(data);
        return;
      }

      // Serve custom uploaded/recorded voice clips
      if (req.method === 'GET' && pathname.startsWith('/api/voice-clips/')) {
        const file = path.basename(decodeURIComponent(pathname.slice('/api/voice-clips/'.length)));
        const full = path.join(CUSTOM_CLIPS_DIR, file);
        const ext = path.extname(file).toLowerCase();
        const data = await fs.readFile(full);
        res.writeHead(200, { 'Content-Type': MIME_TYPES[ext] || 'audio/wav', 'Cache-Control': 'no-store' });
        res.end(data);
        return;
      }

      // Full state snapshot
      if (req.method === 'GET' && pathname === '/api/state') {
        const sysStats = await bridge.send('stats').catch(() => ({}));
        const nodeMemMb = Math.round(process.memoryUsage().rss / (1024 * 1024));
        const clipFiles = await fs.readdir(CUSTOM_CLIPS_DIR).catch(() => []);
        sendJson(res, 200, {
          ok: true,
          config,
          models: speech.getCatalogWithStatus(),
          modelStatus: {
            status: speech.status,
            modelId: speech.activeModelId,
            progress: speech.downloadProgress,
            error: speech.lastError
          },
          languages: SUPPORTED_LANGUAGES,
          voices: getAllVoices(),
          installedSystemVoices: talkback.getInstalledVoices(),
          voiceClips: clipFiles,
          hotkeys: bridge.hotkeys,
          system: {
            ...sysStats,
            appProcessRamMb: nodeMemMb,
            cpuCores: os.cpus().length,
            cpuModel: os.cpus()[0]?.model || 'x64 CPU'
          },
          history: commandHistory.slice(0, 30)
        });
        return;
      }

      if (req.method === 'GET' && pathname === '/api/stats') {
        const sysStats = await bridge.send('stats').catch(() => ({}));
        const nodeMemMb = Math.round(process.memoryUsage().rss / (1024 * 1024));
        sendJson(res, 200, { ok: true, ...sysStats, appProcessRamMb: nodeMemMb });
        return;
      }

      if (req.method === 'GET' && pathname === '/api/windows') {
        const w = await bridge.send('windows');
        sendJson(res, 200, { ok: true, windows: w.windows || [] });
        return;
      }

      if (req.method === 'GET' && pathname === '/api/apps') {
        const refresh = urlObj.searchParams.get('refresh') === '1';
        const a = await bridge.send('list_apps', { refresh });
        sendJson(res, 200, { ok: true, apps: a.apps || [] });
        return;
      }

      if (req.method === 'POST' && pathname === '/api/config') {
        const body = await readJsonBody(req);
        const allowed = [
          'modelId', 'ecoMode', 'language', 'translateToEnglish',
          'operatingMode', 'unmatchedAsDictation', 'talkbackEnabled',
          'activeVoiceId', 'vadSensitivity', 'silenceHoldMs',
          'customVoices', 'customCommands'
        ];
        for (const k of allowed) {
          if (body[k] !== undefined) config[k] = body[k];
        }
        speech.activeModelId = config.modelId;
        await saveConfig();
        broadcast('config', config);
        sendJson(res, 200, { ok: true, config, voices: getAllVoices(), models: speech.getCatalogWithStatus() });
        return;
      }

      if (req.method === 'POST' && pathname === '/api/model/load') {
        const body = await readJsonBody(req);
        const targetModel = body.modelId || config.modelId;
        config.modelId = targetModel;
        await saveConfig();
        await speech.ensureModel(targetModel, config.ecoMode);
        sendJson(res, 200, { ok: true, models: speech.getCatalogWithStatus() });
        return;
      }

      // Raw 16kHz Float32 PCM or WAV transcription + OS execution
      if (req.method === 'POST' && pathname === '/api/transcribe') {
        const rawBuf = await readRawBody(req, 32 * 1024 * 1024);
        const format = (urlObj.searchParams.get('format') || 'f32le').toLowerCase();

        let float32Pcm;
        if (format === 'wav' || (rawBuf.length > 12 && rawBuf.toString('ascii', 0, 4) === 'RIFF')) {
          float32Pcm = decodeWavToFloat32(rawBuf, 16000);
        } else {
          const alignedLen = rawBuf.byteLength - (rawBuf.byteLength % 4);
          float32Pcm = new Float32Array(
            rawBuf.buffer,
            rawBuf.byteOffset,
            alignedLen / 4
          );
        }

        const stt = await speech.transcribePcm16k(float32Pcm, {
          modelId: config.modelId,
          language: config.language,
          translateToEnglish: config.translateToEnglish,
          ecoMode: config.ecoMode
        });

        if (stt.skipped || !stt.text) {
          sendJson(res, 200, { ok: true, skipped: true, stt });
          return;
        }

        const processed = await processRecognizedText(stt.text, stt);
        sendJson(res, 200, { ok: true, stt, entry: processed.entry });
        return;
      }

      // Execute text command / quick control action directly
      if (req.method === 'POST' && pathname === '/api/command/run') {
        const body = await readJsonBody(req);
        if (body.bridgeCmd) {
          const r = await bridge.send(body.bridgeCmd, body.params || {});
          sendJson(res, 200, { ok: true, result: r });
          return;
        }
        const processed = await processRecognizedText(body.text || '', {
          engine: 'manual',
          language: config.language,
          latencyMs: 1
        });
        sendJson(res, 200, processed);
        return;
      }

      // Live Custom Voice Studio preview
      if (req.method === 'POST' && pathname === '/api/talkback/test') {
        const body = await readJsonBody(req);
        const sampleText = body.text || 'Hello! I am your custom Windows voice assistant, ready to control your computer.';
        const voiceProfile = body.voice || getActiveVoice();
        const lang = body.language || config.language || 'en';
        const audio = await talkback.synthesize(sampleText, voiceProfile, lang, true);
        sendJson(res, 200, { ok: true, talkback: audio });
        return;
      }

      // Upload custom audio clip for custom talkback voice
      if (req.method === 'POST' && pathname === '/api/voice-clips/upload') {
        const rawName = urlObj.searchParams.get('name') || `clip_${Date.now()}.wav`;
        const safeName = path.basename(rawName).replace(/[^a-zA-Z0-9._-]/g, '_');
        const buf = await readRawBody(req, 15 * 1024 * 1024);
        const out = path.join(CUSTOM_CLIPS_DIR, safeName);
        await fs.writeFile(out, buf);
        const clipFiles = await fs.readdir(CUSTOM_CLIPS_DIR);
        sendJson(res, 200, { ok: true, fileName: safeName, voiceClips: clipFiles });
        return;
      }

      // Static frontend files
      let relPath = pathname === '/' ? 'index.html' : pathname.slice(1);
      const safePath = path.normalize(relPath).replace(/^(\.\.(\/|\\|$))+/, '');
      const fullStatic = path.join(PUBLIC_DIR, safePath);
      if (fullStatic.startsWith(PUBLIC_DIR) && fsSync.existsSync(fullStatic) && fsSync.statSync(fullStatic).isFile()) {
        const ext = path.extname(fullStatic).toLowerCase();
        const content = await fs.readFile(fullStatic);
        res.writeHead(200, {
          'Content-Type': MIME_TYPES[ext] || 'application/octet-stream',
          'Cache-Control': 'no-cache'
        });
        res.end(content);
        return;
      }

      sendJson(res, 404, { ok: false, error: 'Not found' });
    } catch (err) {
      sendJson(res, 500, { ok: false, error: err.message });
    }
  });

  const preferredPort = options.port ?? Number(process.env.VOXPILOT_PORT || 47821);
  const actualPort = await listenWithFallback(server, preferredPort);
  const url = `http://127.0.0.1:${actualPort}`;

  return {
    url,
    port: actualPort,
    server,
    bridge,
    speech,
    talkback,
    async close() {
      for (const client of sseClients) {
        try { client.end(); } catch {}
      }
      sseClients.clear();
      bridge.stop();
      await new Promise((resolve) => server.close(() => resolve()));
    }
  };
}

function listenWithFallback(server, startPort) {
  return new Promise((resolve, reject) => {
    const tryPort = (port) => {
      const onError = (err) => {
        server.off('listening', onListening);
        if (err.code === 'EADDRINUSE' && port !== 0) {
          tryPort(0);
        } else {
          reject(err);
        }
      };
      const onListening = () => {
        server.off('error', onError);
        const addr = server.address();
        resolve(typeof addr === 'object' ? addr.port : port);
      };
      server.once('error', onError);
      server.once('listening', onListening);
      server.listen(port, '127.0.0.1');
    };
    tryPort(startPort);
  });
}

function sendJson(res, status, obj) {
  res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8' });
  res.end(JSON.stringify(obj));
}

function readRawBody(req, maxBytes = 10 * 1024 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let total = 0;
    req.on('data', (chunk) => {
      total += chunk.length;
      if (total > maxBytes) {
        reject(new Error('Request payload too large'));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => resolve(Buffer.concat(chunks)));
    req.on('error', reject);
  });
}

async function readJsonBody(req) {
  const buf = await readRawBody(req, 2 * 1024 * 1024);
  if (!buf.length) return {};
  return JSON.parse(buf.toString('utf8'));
}

function launchNativeDesktopShell(appUrl) {
  const edgeCandidates = [
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe'
  ];
  const edgeExe = edgeCandidates.find((p) => fsSync.existsSync(p));
  if (edgeExe) {
    const child = spawn(
      edgeExe,
      [`--app=${appUrl}`, '--window-size=1220,810', '--disable-features=Translate'],
      { detached: true, stdio: 'ignore' }
    );
    child.unref();
    return 'Edge Native App Shell';
  }
  const fallback = spawn('cmd.exe', ['/c', 'start', '', appUrl], { detached: true, stdio: 'ignore' });
  fallback.unref();
  return 'Default Browser';
}

// Run directly if invoked as main entry point
const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  createVoxPilotApp()
    .then((app) => {
      console.log(`VoxPilot Local Voice OS Controller running at ${app.url}`);
      if (process.argv.includes('--launch')) {
        const shellName = launchNativeDesktopShell(app.url);
        console.log(`Opened desktop interface via ${shellName}`);
      }
      const shutdown = async () => {
        await app.close();
        process.exit(0);
      };
      process.on('SIGINT', shutdown);
      process.on('SIGTERM', shutdown);
    })
    .catch((err) => {
      console.error('Failed to start VoxPilot:', err);
      process.exit(1);
    });
}
