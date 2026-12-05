const state = {
  config: {},
  models: [],
  languages: [],
  voices: [],
  installedSystemVoices: [],
  voiceClips: [],
  installedApps: [],
  openWindows: [],
  listening: false,
  pushActive: false,
  transcribing: false,
  playingTalkback: false,
  talkbackGuardUntil: 0,
  editingVoiceId: 'nova'
};

// Audio capture & DSP state
let audioCtx = null;
let micStream = null;
let workletNode = null;
let currentRms = 0;
let activePlaybackSource = null;

// Pre-roll ring buffer (280ms @ 16kHz = 4480 samples) so initial consonants are never clipped
const SAMPLE_RATE = 16000;
const PRE_ROLL_SAMPLES = Math.floor(SAMPLE_RATE * 0.28);
let preRollChunks = [];
let preRollLen = 0;
let speechChunks = [];
let speechSamples = 0;
let inSpeech = false;
let lastSpeechTime = 0;

// DOM Elements
const el = (id) => document.getElementById(id);

async function api(url, opts = {}) {
  const res = await fetch(url, opts);
  const data = await res.json();
  if (!res.ok || data.ok === false) {
    throw new Error(data.error || `Request failed (${res.status})`);
  }
  return data;
}

/* ===========================
   INITIALIZATION & LIVE SSE
   =========================== */
async function initApp() {
  bindTabs();
  bindCockpitControls();
  bindVoiceStudio();
  bindWindowsPanel();
  bindMacrosPanel();
  bindModelsPanel();
  startWaveformLoop();

  await refreshFullState();
  connectEventStream();
  setInterval(pollSystemStats, 3000);
}

async function refreshFullState() {
  const data = await api('/api/state');
  state.config = data.config;
  state.models = data.models || [];
  state.languages = data.languages || [];
  state.voices = data.voices || [];
  state.installedSystemVoices = data.installedSystemVoices || [];
  state.voiceClips = data.voiceClips || [];

  applyConfigToUi();
  renderLanguages();
  renderVoicesAll();
  renderMacros();
  renderModels();
  updateHotkeys(data.hotkeys);
  updateSystemLabels(data.system);

  const feed = el('activityFeed');
  if (Array.isArray(data.history) && data.history.length > 0) {
    feed.innerHTML = '';
    for (const item of [...data.history].reverse()) {
      appendActivityItem(item, false);
    }
  }

  loadVoiceIntoEditor(state.config.activeVoiceId || 'nova');
  refreshOpenWindows().catch(() => {});
  refreshInstalledApps().catch(() => {});
}

function connectEventStream() {
  const es = new EventSource('/api/events');

  es.addEventListener('activity', (ev) => {
    const entry = JSON.parse(ev.data);
    appendActivityItem(entry, true);
    if (entry.talkback && entry.talkback.audioUrl) {
      playTalkbackAudio(entry.talkback).catch(() => {});
    }
  });

  es.addEventListener('config', (ev) => {
    state.config = JSON.parse(ev.data);
    applyConfigToUi();
  });

  es.addEventListener('model_status', (ev) => {
    const st = JSON.parse(ev.data);
    handleModelStatusEvent(st);
  });

  es.addEventListener('hotkeys', (ev) => {
    updateHotkeys(JSON.parse(ev.data));
  });

  es.addEventListener('hotkey', async (ev) => {
    const { action } = JSON.parse(ev.data);
    if (action === 'toggle_listen') {
      await toggleContinuousListening();
    } else if (action === 'push_dictate') {
      const nextMode = state.config.operatingMode === 'dictation' ? 'command' : 'dictation';
      await updateConfig({ operatingMode: nextMode });
      if (!state.listening) await startListening();
    } else if (action === 'stop_talkback') {
      stopTalkbackPlayback();
    }
  });
}

async function pollSystemStats() {
  try {
    const st = await api('/api/stats');
    updateSystemLabels(st);
  } catch {}
}

function updateHotkeys(hk = {}) {
  if (hk.toggleListen) el('hkToggleLabel').textContent = hk.toggleListen;
  if (hk.quickDictate) el('hkDictateLabel').textContent = hk.quickDictate;
  if (hk.stopTalkback) el('hkMuteLabel').textContent = hk.stopTalkback;
}

function updateSystemLabels(sys = {}) {
  if (sys.activeWindowTitle) {
    el('activeWinLabel').textContent = sys.activeWindowTitle.slice(0, 32);
  }
  if (sys.appProcessRamMb !== undefined) {
    el('appRamLabel').textContent = `${sys.appProcessRamMb} MB`;
    el('specFootprint').textContent = `${sys.appProcessRamMb} MB local process`;
  }
  if (sys.ramPercent !== undefined) {
    el('sysRamLabel').textContent = `${sys.ramPercent}%`;
  }
  if (sys.cpuModel) el('specCpu').textContent = sys.cpuModel;
  if (sys.cpuCores) el('specCores').textContent = `${sys.cpuCores} threads`;
  if (sys.totalRamMb) el('specRam').textContent = `${(sys.totalRamMb / 1024).toFixed(1)} GB (${sys.freeRamMb} MB free)`;
}

/* ===========================
   NAVIGATION TABS
   =========================== */
function bindTabs() {
  document.querySelectorAll('.nav-item').forEach((btn) => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.nav-item').forEach((b) => b.classList.remove('active'));
      document.querySelectorAll('.tab-panel').forEach((p) => p.classList.remove('active'));
      btn.classList.add('active');
      const target = el(`tab-${btn.dataset.tab}`);
      if (target) target.classList.add('active');
      if (btn.dataset.tab === 'windows') {
        refreshOpenWindows().catch(() => {});
      }
    });
  });
}

/* ===========================
   MICROPHONE & SMART 16kHz VAD
   =========================== */
const WORKLET_CODE = `
class Pcm16kProcessor extends AudioWorkletProcessor {
  constructor() {
    super();
    this.buf = [];
  }
  process(inputs) {
    const input = inputs[0];
    if (!input || !input[0]) return true;
    const ch = input[0];
    // Downsample from sampleRate to 16000 Hz
    const ratio = sampleRate / 16000;
    const outLen = Math.max(1, Math.floor(ch.length / ratio));
    const down = new Float32Array(outLen);
    for (let i = 0; i < outLen; i++) {
      const idx = Math.min(ch.length - 1, Math.floor(i * ratio));
      down[i] = ch[idx];
    }
    this.port.postMessage(down, [down.buffer]);
    return true;
  }
}
registerProcessor('pcm-16k-processor', Pcm16kProcessor);
`;

async function ensureAudioPipeline() {
  if (!audioCtx) {
    audioCtx = new (window.AudioContext || window.webkitAudioContext)();
  }
  if (audioCtx.state === 'suspended') {
    await audioCtx.resume();
  }
  if (micStream) return;

  micStream = await navigator.mediaDevices.getUserMedia({
    audio: {
      channelCount: 1,
      echoCancellation: true,
      noiseSuppression: true,
      autoGainControl: true
    }
  });

  const source = audioCtx.createMediaStreamSource(micStream);

  try {
    const blob = new Blob([WORKLET_CODE], { type: 'application/javascript' });
    const url = URL.createObjectURL(blob);
    await audioCtx.audioWorklet.addModule(url);
    URL.revokeObjectURL(url);
    workletNode = new AudioWorkletNode(audioCtx, 'pcm-16k-processor');
    workletNode.port.onmessage = (e) => onPcm16kChunk(new Float32Array(e.data));
    source.connect(workletNode);
  } catch {
    // Fallback for restricted contexts
    const proc = audioCtx.createScriptProcessor(2048, 1, 1);
    const ratio = audioCtx.sampleRate / SAMPLE_RATE;
    proc.onaudioprocess = (ev) => {
      const ch = ev.inputBuffer.getChannelData(0);
      const outLen = Math.max(1, Math.floor(ch.length / ratio));
      const down = new Float32Array(outLen);
      for (let i = 0; i < outLen; i++) {
        down[i] = ch[Math.min(ch.length - 1, Math.floor(i * ratio))];
      }
      onPcm16kChunk(down);
    };
    source.connect(proc);
    proc.connect(audioCtx.destination);
    workletNode = proc;
  }
}

function onPcm16kChunk(chunk) {
  let sq = 0;
  for (let i = 0; i < chunk.length; i++) sq += chunk[i] * chunk[i];
  const rms = Math.sqrt(sq / Math.max(1, chunk.length));
  currentRms = currentRms * 0.65 + rms * 0.35;

  if (!state.listening && !state.pushActive) return;

  // Prevent Talkback speaker audio from triggering self-recognition
  const now = performance.now();
  if (state.playingTalkback || now < state.talkbackGuardUntil) {
    return;
  }

  // Push-to-Talk records continuously until button release
  if (state.pushActive) {
    speechChunks.push(chunk);
    speechSamples += chunk.length;
    return;
  }

  // Hands-free VAD state machine
  const gate = Number(state.config.vadSensitivity || 0.016);
  const holdMs = Number(state.config.silenceHoldMs || 750);

  if (!inSpeech) {
    preRollChunks.push(chunk);
    preRollLen += chunk.length;
    while (preRollLen > PRE_ROLL_SAMPLES && preRollChunks.length > 1) {
      preRollLen -= preRollChunks.shift().length;
    }

    if (rms >= gate) {
      inSpeech = true;
      lastSpeechTime = now;
      speechChunks = [...preRollChunks];
      speechSamples = preRollLen;
      preRollChunks = [];
      preRollLen = 0;
      el('btnListenToggle').classList.add('speaking-active');
    }
  } else {
    speechChunks.push(chunk);
    speechSamples += chunk.length;

    if (rms >= gate * 0.78) {
      lastSpeechTime = now;
    }

    const silenceElapsed = now - lastSpeechTime;
    const maxSamples = SAMPLE_RATE * 16; // 16s safety cap per phrase
    if (silenceElapsed >= holdMs || speechSamples >= maxSamples) {
      inSpeech = false;
      el('btnListenToggle').classList.remove('speaking-active');
      const captured = mergeFloat32Chunks(speechChunks, speechSamples);
      speechChunks = [];
      speechSamples = 0;
      if (captured.length >= SAMPLE_RATE * 0.25) {
        submitUtterancePcm(captured);
      }
    }
  }
}

function mergeFloat32Chunks(chunks, totalLength) {
  const out = new Float32Array(totalLength);
  let offset = 0;
  for (const c of chunks) {
    out.set(c, offset);
    offset += c.length;
  }
  return out;
}

async function submitUtterancePcm(float32Pcm) {
  state.transcribing = true;
  updateListenBadges();
  try {
    await fetch('/api/transcribe?format=f32le', {
      method: 'POST',
      headers: { 'Content-Type': 'application/octet-stream' },
      body: float32Pcm.buffer
    });
  } catch (err) {
    appendSystemNotice(`Recognition error: ${err.message}`);
  } finally {
    state.transcribing = false;
    updateListenBadges();
  }
}

async function startListening() {
  try {
    await ensureAudioPipeline();
    state.listening = true;
    inSpeech = false;
    speechChunks = [];
    speechSamples = 0;
    updateListenBadges();
    // Warm up the selected AI model in background if not yet loaded
    api('/api/model/load', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ modelId: state.config.modelId })
    }).catch(() => {});
  } catch (err) {
    appendSystemNotice(`Microphone access blocked or unavailable: ${err.message}`);
  }
}

function stopListening() {
  state.listening = false;
  inSpeech = false;
  speechChunks = [];
  speechSamples = 0;
  el('btnListenToggle').classList.remove('speaking-active');
  updateListenBadges();
}

async function toggleContinuousListening() {
  if (state.listening) stopListening();
  else await startListening();
}

function updateListenBadges() {
  const badge = el('listenBadge');
  const orb = el('btnListenToggle');
  const title = el('orbStateTitle');

  if (state.transcribing) {
    badge.className = 'pill pill-busy';
    badge.textContent = 'Recognizing...';
    title.textContent = 'Running Local AI Speech Model...';
    return;
  }

  if (state.listening || state.pushActive) {
    badge.className = 'pill pill-listening';
    badge.textContent = state.config.operatingMode === 'dictation' ? 'Dictating Live' : 'Listening';
    orb.classList.add('listening');
    title.textContent = state.pushActive
      ? 'Recording Push-to-Talk — Release to Execute'
      : 'Hands-Free Active — Speak Any Command';
  } else {
    badge.className = 'pill pill-idle';
    badge.textContent = 'Standby';
    orb.classList.remove('listening');
    title.textContent = 'Click to Start Hands-Free Control';
  }
}

/* ===========================
   REAL-TIME WEBAUDIO DSP TALKBACK
   =========================== */
async function playTalkbackAudio(tb) {
  if (!tb || !tb.audioUrl) return;
  stopTalkbackPlayback();

  if (!audioCtx) {
    audioCtx = new (window.AudioContext || window.webkitAudioContext)();
  }
  if (audioCtx.state === 'suspended') {
    await audioCtx.resume();
  }

  const res = await fetch(tb.audioUrl);
  const arrBuf = await res.arrayBuffer();
  const audioBuf = await audioCtx.decodeAudioData(arrBuf);

  const dsp = tb.dsp || {};
  const pitchSemis = Number(dsp.pitchSemitones || 0);
  const bassDb = Number(dsp.bassDb || 0);
  const trebleDb = Number(dsp.trebleDb || 0);
  const roboticMix = Number(dsp.roboticMix || 0);
  const vol = dsp.volume !== undefined ? Number(dsp.volume) : 0.95;

  const src = audioCtx.createBufferSource();
  src.buffer = audioBuf;
  src.playbackRate.value = Math.pow(2, pitchSemis / 12);

  // Bass Warmth EQ
  const lowShelf = audioCtx.createBiquadFilter();
  lowShelf.type = 'lowshelf';
  lowShelf.frequency.value = 190;
  lowShelf.gain.value = bassDb;

  // Treble Clarity EQ
  const highShelf = audioCtx.createBiquadFilter();
  highShelf.type = 'highshelf';
  highShelf.frequency.value = 3500;
  highShelf.gain.value = trebleDb;

  const masterGain = audioCtx.createGain();
  masterGain.gain.value = Math.max(0, Math.min(1.5, vol));

  src.connect(lowShelf);
  lowShelf.connect(highShelf);

  let ringOsc = null;
  if (roboticMix > 0.02) {
    const dryGain = audioCtx.createGain();
    dryGain.gain.value = 1 - roboticMix * 0.65;

    const wetMod = audioCtx.createGain();
    wetMod.gain.value = 0;

    const wetScale = audioCtx.createGain();
    wetScale.gain.value = roboticMix;

    ringOsc = audioCtx.createOscillator();
    ringOsc.type = 'sine';
    ringOsc.frequency.value = 62;
    ringOsc.connect(wetMod.gain);
    ringOsc.start();

    highShelf.connect(dryGain);
    dryGain.connect(masterGain);

    highShelf.connect(wetMod);
    wetMod.connect(wetScale);
    wetScale.connect(masterGain);
  } else {
    highShelf.connect(masterGain);
  }

  masterGain.connect(audioCtx.destination);

  state.playingTalkback = true;
  activePlaybackSource = { src, ringOsc };

  src.onended = () => {
    if (ringOsc) {
      try { ringOsc.stop(); } catch {}
    }
    state.playingTalkback = false;
    state.talkbackGuardUntil = performance.now() + 220;
    activePlaybackSource = null;
  };

  src.start(0);
}

function stopTalkbackPlayback() {
  if (activePlaybackSource) {
    try { activePlaybackSource.src.stop(); } catch {}
    if (activePlaybackSource.ringOsc) {
      try { activePlaybackSource.ringOsc.stop(); } catch {}
    }
    activePlaybackSource = null;
  }
  state.playingTalkback = false;
  fetch('/api/command/run', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ bridgeCmd: 'stop_speaking' })
  }).catch(() => {});
}

/* ===========================
   COCKPIT UI BINDINGS
   =========================== */
function bindCockpitControls() {
  el('btnListenToggle').addEventListener('click', toggleContinuousListening);

  const ptt = el('btnPushToTalk');
  const startPtt = async () => {
    await ensureAudioPipeline();
    state.pushActive = true;
    speechChunks = [];
    speechSamples = 0;
    updateListenBadges();
  };
  const endPtt = () => {
    if (!state.pushActive) return;
    state.pushActive = false;
    const captured = mergeFloat32Chunks(speechChunks, speechSamples);
    speechChunks = [];
    speechSamples = 0;
    updateListenBadges();
    if (captured.length >= SAMPLE_RATE * 0.2) {
      submitUtterancePcm(captured);
    }
  };

  ptt.addEventListener('mousedown', startPtt);
  window.addEventListener('mouseup', endPtt);
  ptt.addEventListener('touchstart', (e) => { e.preventDefault(); startPtt(); });
  window.addEventListener('touchend', endPtt);

  el('btnSilenceTalkback').addEventListener('click', stopTalkbackPlayback);

  el('selectMode').addEventListener('change', (e) => updateConfig({ operatingMode: e.target.value }));
  el('selectLanguage').addEventListener('change', (e) => updateConfig({ language: e.target.value }));
  el('selectQuickVoice').addEventListener('change', (e) => {
    updateConfig({ activeVoiceId: e.target.value });
    loadVoiceIntoEditor(e.target.value);
  });

  el('chkTalkback').addEventListener('change', (e) => updateConfig({ talkbackEnabled: e.target.checked }));
  el('chkTranslateCmd').addEventListener('change', (e) => updateConfig({ translateToEnglish: e.target.checked }));

  el('rngVad').addEventListener('input', (e) => {
    el('lblVadVal').textContent = Number(e.target.value).toFixed(3);
  });
  el('rngVad').addEventListener('change', (e) => updateConfig({ vadSensitivity: Number(e.target.value) }));

  el('rngSilence').addEventListener('input', (e) => {
    el('lblSilenceVal').textContent = `${e.target.value} ms`;
  });
  el('rngSilence').addEventListener('change', (e) => updateConfig({ silenceHoldMs: Number(e.target.value) }));

  el('manualCommandForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const input = el('manualCommandInput');
    const text = input.value.trim();
    if (!text) return;
    input.value = '';
    await runManualTextCommand(text);
  });

  document.querySelectorAll('.cmd-chip').forEach((chip) => {
    chip.addEventListener('click', () => runManualTextCommand(chip.dataset.cmd));
  });

  el('btnClearLog').addEventListener('click', () => {
    el('activityFeed').innerHTML = '<div class="empty-state">Stream cleared. Ready for next voice command.</div>';
  });
}

async function runManualTextCommand(text) {
  try {
    await api('/api/command/run', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text })
    });
  } catch (err) {
    appendSystemNotice(`Command failed: ${err.message}`);
  }
}

async function updateConfig(patch) {
  const res = await api('/api/config', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(patch)
  });
  state.config = res.config;
  state.voices = res.voices || state.voices;
  state.models = res.models || state.models;
  applyConfigToUi();
  renderVoicesAll();
  renderModels();
}

function applyConfigToUi() {
  const c = state.config;
  el('selectMode').value = c.operatingMode || 'command';
  el('chkTalkback').checked = c.talkbackEnabled !== false;
  el('chkTranslateCmd').checked = Boolean(c.translateToEnglish);
  el('chkEcoMode').checked = c.ecoMode !== false;
  el('chkUnmatchedDictation').checked = Boolean(c.unmatchedAsDictation);

  el('rngVad').value = c.vadSensitivity || 0.016;
  el('lblVadVal').textContent = Number(c.vadSensitivity || 0.016).toFixed(3);
  el('rngSilence').value = c.silenceHoldMs || 750;
  el('lblSilenceVal').textContent = `${c.silenceHoldMs || 750} ms`;

  document.body.classList.toggle('eco-mode', c.ecoMode !== false);
  el('ecoBadge').classList.toggle('hidden', c.ecoMode === false);

  const activeModel = state.models.find((m) => m.id === c.modelId);
  el('modelBadge').textContent = `Model: ${activeModel ? activeModel.name.split('(')[0].trim() : c.modelId}`;

  if (el('selectLanguage').options.length > 0) {
    el('selectLanguage').value = c.language || 'auto';
  }
  if (el('selectQuickVoice').options.length > 0) {
    el('selectQuickVoice').value = c.activeVoiceId || 'nova';
  }
  updateListenBadges();
}

function renderLanguages() {
  const sel = el('selectLanguage');
  sel.innerHTML = '';
  for (const lang of state.languages) {
    const opt = document.createElement('option');
    opt.value = lang.code;
    opt.textContent = lang.label;
    sel.appendChild(opt);
  }
  sel.value = state.config.language || 'auto';
}

/* ===========================
   LIVE FEED & WAVEFORM
   =========================== */
function appendActivityItem(entry, prepend = true) {
  const feed = el('activityFeed');
  const empty = feed.querySelector('.empty-state');
  if (empty) empty.remove();

  const div = document.createElement('div');
  div.className = `log-item ${entry.matched ? '' : 'unmatched'}`;

  const timeStr = new Date(entry.timestamp || Date.now()).toLocaleTimeString();
  const tbText = entry.talkback?.text ? `<div class="log-talkback">Talkback: "${escapeHtml(entry.talkback.text)}"</div>` : '';

  div.innerHTML = `
    <div class="log-top">
      <span>${escapeHtml(entry.engine || 'whisper')} • ${escapeHtml(entry.language || 'auto')} • ${entry.latencyMs || 0} ms</span>
      <span>${timeStr}</span>
    </div>
    <div class="log-said">“${escapeHtml(entry.transcript)}”</div>
    <div class="log-action">${escapeHtml(entry.summary || '')}</div>
    ${tbText}
  `;

  if (prepend) feed.prepend(div);
  else feed.appendChild(div);
}

function appendSystemNotice(msg) {
  appendActivityItem({
    timestamp: new Date().toISOString(),
    transcript: 'System Notice',
    engine: 'voxpilot',
    language: '-',
    latencyMs: 0,
    matched: false,
    summary: msg
  });
}

function startWaveformLoop() {
  const canvas = el('waveCanvas');
  const ctx = canvas.getContext('2d');
  const bars = new Array(36).fill(0.04);

  const tick = () => {
    bars.shift();
    bars.push(Math.min(1, currentRms * 12 + 0.03));

    ctx.clearRect(0, 0, canvas.width, canvas.height);
    const w = canvas.width / bars.length;
    const mid = canvas.height / 2;
    const gateRatio = Math.min(1, Number(state.config.vadSensitivity || 0.016) * 12);

    // Draw VAD threshold line
    ctx.strokeStyle = 'rgba(56, 189, 248, 0.22)';
    ctx.beginPath();
    ctx.moveTo(0, mid - gateRatio * (mid - 4));
    ctx.lineTo(canvas.width, mid - gateRatio * (mid - 4));
    ctx.stroke();

    for (let i = 0; i < bars.length; i++) {
      const h = Math.max(3, bars[i] * (canvas.height - 8));
      ctx.fillStyle = inSpeech ? '#34d399' : '#38bdf8';
      ctx.fillRect(i * w + 2, mid - h / 2, Math.max(2, w - 4), h);
    }

    const delay = state.config.ecoMode !== false ? 65 : 32;
    setTimeout(() => requestAnimationFrame(tick), delay);
  };
  tick();
}

/* ===========================
   CUSTOM TALKBACK VOICE STUDIO
   =========================== */
function bindVoiceStudio() {
  const sliders = [
    ['vePitch', 'lblVePitch', (v) => `${v > 0 ? '+' : ''}${v} st`],
    ['veSpeed', 'lblVeSpeed', (v) => `${Number(v).toFixed(2)}x`],
    ['veBass', 'lblVeBass', (v) => `${v > 0 ? '+' : ''}${v} dB`],
    ['veTreble', 'lblVeTreble', (v) => `${v > 0 ? '+' : ''}${v} dB`],
    ['veRobot', 'lblVeRobot', (v) => `${Math.round(v * 100)}%`],
    ['veVol', 'lblVeVol', (v) => `${v}%`]
  ];

  for (const [id, lblId, fmt] of sliders) {
    el(id).addEventListener('input', (e) => {
      el(lblId).textContent = fmt(Number(e.target.value));
    });
  }

  el('btnNewVoice').addEventListener('click', () => {
    const newId = `custom-${Date.now()}`;
    state.editingVoiceId = newId;
    el('voiceEditorHeading').textContent = 'Create New Custom Talkback Voice';
    el('veId').value = newId;
    el('veName').value = 'My Custom Assistant';
    el('veEngine').value = 'sapi-dsp';
    el('veSysVoice').value = '';
    el('veStyle').value = 'friendly';
    el('vePitch').value = 0; el('lblVePitch').textContent = '0 st';
    el('veSpeed').value = 1.05; el('lblVeSpeed').textContent = '1.05x';
    el('veBass').value = 2; el('lblVeBass').textContent = '+2 dB';
    el('veTreble').value = 2; el('lblVeTreble').textContent = '+2 dB';
    el('veRobot').value = 0; el('lblVeRobot').textContent = '0%';
    el('veVol').value = 95; el('lblVeVol').textContent = '95%';
    el('vePrefix').value = '';
    el('veClipSelect').value = '';
    el('veUseClip').checked = false;
    el('btnDeleteVoice').classList.add('hidden');
  });

  el('btnPreviewVoice').addEventListener('click', async () => {
    const profile = collectEditorVoiceProfile();
    const text = el('veSampleText').value.trim() || 'Testing your custom Windows talkback voice.';
    const res = await api('/api/talkback/test', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ text, voice: profile, language: state.config.language })
    });
    if (res.talkback) {
      await playTalkbackAudio(res.talkback);
    }
  });

  el('veClipUpload').addEventListener('change', async (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const buf = await file.arrayBuffer();
    const res = await api(`/api/voice-clips/upload?name=${encodeURIComponent(file.name)}`, {
      method: 'POST',
      body: buf
    });
    state.voiceClips = res.voiceClips || [];
    renderVoiceClipOptions();
    el('veClipSelect').value = res.fileName;
    el('veUseClip').checked = true;
  });

  el('btnRecordClip').addEventListener('click', recordThreeSecondVoiceClip);

  el('voiceEditorForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const profile = collectEditorVoiceProfile();
    const existingBuiltIn = state.voices.find((v) => v.id === profile.id && v.builtIn);

    if (existingBuiltIn) {
      // Save customized copy so built-in presets remain available too
      profile.id = `custom-${profile.id}-${Date.now().toString().slice(-4)}`;
      profile.builtIn = false;
      if (!profile.name.includes('(Custom)')) profile.name += ' (Custom)';
    }

    const customList = Array.isArray(state.config.customVoices) ? [...state.config.customVoices] : [];
    const idx = customList.findIndex((v) => v.id === profile.id);
    if (idx >= 0) customList[idx] = profile;
    else customList.push(profile);

    await updateConfig({ customVoices: customList, activeVoiceId: profile.id });
    loadVoiceIntoEditor(profile.id);
  });

  el('btnDeleteVoice').addEventListener('click', async () => {
    const id = el('veId').value;
    const customList = (state.config.customVoices || []).filter((v) => v.id !== id);
    await updateConfig({ customVoices: customList, activeVoiceId: 'nova' });
    loadVoiceIntoEditor('nova');
  });
}

function collectEditorVoiceProfile() {
  return {
    id: el('veId').value || `custom-${Date.now()}`,
    name: el('veName').value.trim() || 'Custom Voice',
    builtIn: false,
    engine: el('veEngine').value,
    systemVoiceName: el('veSysVoice').value,
    style: el('veStyle').value,
    pitchSemitones: Number(el('vePitch').value),
    speed: Number(el('veSpeed').value),
    bassDb: Number(el('veBass').value),
    trebleDb: Number(el('veTreble').value),
    roboticMix: Number(el('veRobot').value),
    volume: Number(el('veVol').value),
    prefixPhrase: el('vePrefix').value.trim(),
    customClipFile: el('veClipSelect').value,
    useClipForConfirmations: el('veUseClip').checked
  };
}

function renderVoicesAll() {
  // Quick cockpit selector
  const quickSel = el('selectQuickVoice');
  quickSel.innerHTML = '';
  for (const v of state.voices) {
    const opt = document.createElement('option');
    opt.value = v.id;
    opt.textContent = v.name;
    quickSel.appendChild(opt);
  }
  quickSel.value = state.config.activeVoiceId || 'nova';

  // Installed Windows voices dropdown
  const sysSel = el('veSysVoice');
  const prevVal = sysSel.value;
  sysSel.innerHTML = '<option value="">Auto-Match Recognition Language</option>';
  for (const sv of state.installedSystemVoices) {
    const opt = document.createElement('option');
    opt.value = sv.name;
    opt.textContent = `${sv.name} (${sv.culture})`;
    sysSel.appendChild(opt);
  }
  sysSel.value = prevVal;

  renderVoiceClipOptions();

  // Voice cards list
  const list = el('voiceCardsList');
  list.innerHTML = '';
  for (const v of state.voices) {
    const isActive = v.id === state.config.activeVoiceId;
    const card = document.createElement('div');
    card.className = `item-card ${isActive ? 'selected' : ''}`;
    card.innerHTML = `
      <div>
        <div class="item-title">${escapeHtml(v.name)} ${isActive ? '• Active' : ''}</div>
        <div class="item-meta">Pitch ${v.pitchSemitones > 0 ? '+' : ''}${v.pitchSemitones}st • Speed ${Number(v.speed).toFixed(2)}x • ${v.engine === 'neural-mms' ? 'Local Neural AI' : 'Zero-RAM DSP'}</div>
      </div>
      <div class="item-actions">
        <button class="btn-xs" data-act="test">Test</button>
        <button class="btn-xs" data-act="edit">Customize</button>
        ${!isActive ? '<button class="btn-xs" data-act="use">Use</button>' : ''}
      </div>
    `;

    card.querySelector('[data-act="test"]').addEventListener('click', async () => {
      const r = await api('/api/talkback/test', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ voice: v, text: `Hi, this is ${v.name.split('—')[0].trim()}, ready to control Windows.` })
      });
      if (r.talkback) playTalkbackAudio(r.talkback);
    });

    card.querySelector('[data-act="edit"]').addEventListener('click', () => loadVoiceIntoEditor(v.id));

    const useBtn = card.querySelector('[data-act="use"]');
    if (useBtn) {
      useBtn.addEventListener('click', () => updateConfig({ activeVoiceId: v.id }));
    }

    list.appendChild(card);
  }
}

function renderVoiceClipOptions() {
  const sel = el('veClipSelect');
  const cur = sel.value;
  sel.innerHTML = '<option value="">None (Speak dynamic responses)</option>';
  for (const f of state.voiceClips) {
    const opt = document.createElement('option');
    opt.value = f;
    opt.textContent = f;
    sel.appendChild(opt);
  }
  sel.value = cur;
}

function loadVoiceIntoEditor(voiceId) {
  const v = state.voices.find((x) => x.id === voiceId) || state.voices[0];
  if (!v) return;
  state.editingVoiceId = v.id;
  el('voiceEditorHeading').textContent = v.builtIn ? `Customize Preset: ${v.name}` : `Edit Custom Voice: ${v.name}`;
  el('veId').value = v.id;
  el('veName').value = v.name;
  el('veEngine').value = v.engine || 'sapi-dsp';
  el('veSysVoice').value = v.systemVoiceName || '';
  el('veStyle').value = v.style || 'friendly';
  el('vePitch').value = v.pitchSemitones || 0;
  el('lblVePitch').textContent = `${v.pitchSemitones > 0 ? '+' : ''}${v.pitchSemitones || 0} st`;
  el('veSpeed').value = v.speed || 1;
  el('lblVeSpeed').textContent = `${Number(v.speed || 1).toFixed(2)}x`;
  el('veBass').value = v.bassDb || 0;
  el('lblVeBass').textContent = `${v.bassDb > 0 ? '+' : ''}${v.bassDb || 0} dB`;
  el('veTreble').value = v.trebleDb || 0;
  el('lblVeTreble').textContent = `${v.trebleDb > 0 ? '+' : ''}${v.trebleDb || 0} dB`;
  el('veRobot').value = v.roboticMix || 0;
  el('lblVeRobot').textContent = `${Math.round((v.roboticMix || 0) * 100)}%`;
  el('veVol').value = v.volume ?? 95;
  el('lblVeVol').textContent = `${v.volume ?? 95}%`;
  el('vePrefix').value = v.prefixPhrase || '';
  el('veClipSelect').value = v.customClipFile || '';
  el('veUseClip').checked = Boolean(v.useClipForConfirmations);
  el('btnDeleteVoice').classList.toggle('hidden', Boolean(v.builtIn));
}

async function recordThreeSecondVoiceClip() {
  const btn = el('btnRecordClip');
  btn.disabled = true;
  btn.textContent = 'Recording 3s...';
  try {
    await ensureAudioPipeline();
    const recorded = [];
    let len = 0;
    const origListening = state.listening;
    state.listening = false;

    const tap = audioCtx.createScriptProcessor(2048, 1, 1);
    const src = audioCtx.createMediaStreamSource(micStream);
    tap.onaudioprocess = (ev) => {
      const ch = new Float32Array(ev.inputBuffer.getChannelData(0));
      recorded.push(ch);
      len += ch.length;
    };
    src.connect(tap);
    tap.connect(audioCtx.destination);

    await new Promise((r) => setTimeout(r, 3000));
    src.disconnect();
    tap.disconnect();
    state.listening = origListening;

    const merged = mergeFloat32Chunks(recorded, len);
    const wavBuf = encodePcmToWavArrayBuffer(merged, audioCtx.sampleRate);
    const name = `custom_voice_${Date.now()}.wav`;
    const res = await api(`/api/voice-clips/upload?name=${encodeURIComponent(name)}`, {
      method: 'POST',
      body: wavBuf
    });
    state.voiceClips = res.voiceClips || [];
    renderVoiceClipOptions();
    el('veClipSelect').value = res.fileName;
    el('veUseClip').checked = true;
  } catch (err) {
    appendSystemNotice(`Clip recording failed: ${err.message}`);
  } finally {
    btn.disabled = false;
    btn.textContent = 'Record 3s Clip';
  }
}

function encodePcmToWavArrayBuffer(float32, sampleRate) {
  const buf = new ArrayBuffer(44 + float32.length * 2);
  const view = new DataView(buf);
  const writeStr = (off, s) => { for (let i = 0; i < s.length; i++) view.setUint8(off + i, s.charCodeAt(i)); };
  writeStr(0, 'RIFF');
  view.setUint32(4, 36 + float32.length * 2, true);
  writeStr(8, 'WAVE');
  writeStr(12, 'fmt ');
  view.setUint32(16, 16, true);
  view.setUint16(20, 1, true);
  view.setUint16(22, 1, true);
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 2, true);
  view.setUint16(32, 2, true);
  view.setUint16(34, 16, true);
  writeStr(36, 'data');
  view.setUint32(40, float32.length * 2, true);
  let off = 44;
  for (let i = 0; i < float32.length; i++, off += 2) {
    const s = Math.max(-1, Math.min(1, float32[i]));
    view.setInt16(off, s < 0 ? s * 0x8000 : s * 0x7fff, true);
  }
  return buf;
}

/* ===========================
   WINDOWS & APPS PANEL
   =========================== */
function bindWindowsPanel() {
  el('btnRefreshWindows').addEventListener('click', () => refreshOpenWindows());
  el('appSearchInput').addEventListener('input', () => renderInstalledApps());

  document.querySelectorAll('.zone-cell').forEach((cell) => {
    cell.addEventListener('click', () => {
      const z = Number(cell.dataset.zone);
      api('/api/command/run', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ bridgeCmd: 'mouse', params: { action: 'move_zone', zone: z } })
      });
    });
  });
}

async function refreshOpenWindows() {
  const data = await api('/api/windows');
  state.openWindows = data.windows || [];
  const list = el('openWindowsList');
  list.innerHTML = '';

  for (const w of state.openWindows) {
    const card = document.createElement('div');
    card.className = `item-card ${w.active ? 'selected' : ''}`;
    card.innerHTML = `
      <div style="min-width:0;">
        <div class="item-title" style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeHtml(w.title)}</div>
        <div class="item-meta">${escapeHtml(w.process || 'window')} • Say: "Focus ${escapeHtml((w.process || w.title).slice(0, 18))}"</div>
      </div>
      <div class="item-actions">
        <button class="btn-xs" data-wact="focus">Focus</button>
        <button class="btn-xs" data-wact="snap_left">Left</button>
        <button class="btn-xs" data-wact="snap_right">Right</button>
        <button class="btn-xs" data-wact="minimize">Min</button>
        <button class="btn-xs" data-wact="maximize">Max</button>
      </div>
    `;
    card.querySelectorAll('[data-wact]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        await api('/api/command/run', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            bridgeCmd: 'window_action',
            params: { action: btn.dataset.wact, target: String(w.hwnd) }
          })
        });
        setTimeout(() => refreshOpenWindows().catch(() => {}), 250);
      });
    });
    list.appendChild(card);
  }
}

async function refreshInstalledApps() {
  const data = await api('/api/apps');
  state.installedApps = data.apps || [];
  renderInstalledApps();
}

function renderInstalledApps() {
  const q = el('appSearchInput').value.trim().toLowerCase();
  const grid = el('installedAppsList');
  grid.innerHTML = '';

  const filtered = state.installedApps
    .filter((a) => !q || a.name.toLowerCase().includes(q))
    .slice(0, 90);

  for (const app of filtered) {
    const btn = document.createElement('button');
    btn.className = 'app-tile';
    btn.title = `Click or say: "Open ${app.name}"`;
    btn.textContent = app.name;
    btn.addEventListener('click', () => runManualTextCommand(`open ${app.name}`));
    grid.appendChild(btn);
  }
}

/* ===========================
   CUSTOM MACROS PANEL
   =========================== */
function bindMacrosPanel() {
  el('macroForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const list = Array.isArray(state.config.customCommands) ? [...state.config.customCommands] : [];
    list.unshift({
      id: `macro-${Date.now()}`,
      phrase: el('mcPhrase').value.trim(),
      actionType: el('mcType').value,
      target: el('mcTarget').value.trim(),
      reply: el('mcReply').value.trim(),
      enabled: true
    });
    el('mcPhrase').value = '';
    el('mcTarget').value = '';
    el('mcReply').value = '';
    await updateConfig({ customCommands: list });
    renderMacros();
  });
}

function renderMacros() {
  const listEl = el('macrosList');
  listEl.innerHTML = '';
  const macros = state.config.customCommands || [];
  if (!macros.length) {
    listEl.innerHTML = '<div class="empty-state">No custom macros yet. Add one on the right!</div>';
    return;
  }

  for (const m of macros) {
    const card = document.createElement('div');
    card.className = 'item-card';
    card.innerHTML = `
      <div>
        <div class="item-title">“${escapeHtml(m.phrase)}”</div>
        <div class="item-meta">${escapeHtml(m.actionType)} → ${escapeHtml(m.target)}</div>
      </div>
      <div class="item-actions">
        <button class="btn-xs" data-run="1">Run</button>
        <button class="btn-xs" data-del="1">Delete</button>
      </div>
    `;
    card.querySelector('[data-run]').addEventListener('click', () => runManualTextCommand(m.phrase));
    card.querySelector('[data-del]').addEventListener('click', async () => {
      const next = macros.filter((x) => x.id !== m.id);
      await updateConfig({ customCommands: next });
      renderMacros();
    });
    listEl.appendChild(card);
  }
}

/* ===========================
   LOCAL AI MODELS & LOW-SPEC
   =========================== */
function bindModelsPanel() {
  el('chkEcoMode').addEventListener('change', (e) => updateConfig({ ecoMode: e.target.checked }));
  el('chkUnmatchedDictation').addEventListener('change', (e) => updateConfig({ unmatchedAsDictation: e.target.checked }));
}

function renderModels() {
  const listEl = el('modelsCatalogList');
  listEl.innerHTML = '';

  for (const m of state.models) {
    const isSel = m.id === state.config.modelId;
    const card = document.createElement('div');
    card.className = `item-card ${isSel ? 'selected' : ''}`;
    card.innerHTML = `
      <div>
        <div class="item-title">${escapeHtml(m.name)} <span class="badge-subtle">${escapeHtml(m.badge)}</span></div>
        <div class="item-meta">${escapeHtml(m.sizeLabel)} • ~${m.ramEstimateMb} MB RAM • ${escapeHtml(m.description)}</div>
      </div>
      <div class="item-actions">
        <button class="btn ${isSel ? 'btn-secondary' : 'btn-primary'}" style="padding:6px 12px;font-size:12px;">
          ${isSel ? (m.loaded ? 'Active & Loaded' : 'Load Now') : 'Select & Load'}
        </button>
      </div>
    `;

    card.querySelector('button').addEventListener('click', async () => {
      await api('/api/model/load', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ modelId: m.id })
      });
      await refreshFullState();
    });

    listEl.appendChild(card);
  }
}

function handleModelStatusEvent(st) {
  const banner = el('modelProgressBanner');
  if (st.status === 'downloading') {
    banner.classList.remove('hidden');
    el('modelProgressText').textContent = st.detail || `Downloading ${st.modelId}...`;
    el('modelProgressPct').textContent = `${st.progress || 0}%`;
    el('modelProgressFill').style.width = `${st.progress || 0}%`;
  } else if (st.status === 'ready') {
    el('modelProgressFill').style.width = '100%';
    setTimeout(() => banner.classList.add('hidden'), 800);
  } else if (st.status === 'error') {
    banner.classList.add('hidden');
    appendSystemNotice(`Model load issue: ${st.error}`);
  }
}

function escapeHtml(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

initApp();
