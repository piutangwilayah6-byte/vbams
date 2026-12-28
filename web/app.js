// vbams Web/PWA — Stereo Cardboard VR + In-VR Clickable Dashboard + Real Gemini Live WebSocket + Vision Labels
// Works on iPhone 11 (Safari) and Android (Chrome) with zero Mac/PC/Unity required.

const STORAGE_KEYS = {
  apiKey: 'vbams_gemini_api_key',
  model: 'vbams_gemini_model',
  liveModel: 'vbams_gemini_live_model',
  interval: 'vbams_scan_interval',
  consent: 'vbams_camera_consent_v1',
};

const PERSON_ALIASES = [
  'orang', 'manusia', 'person', 'people', 'human', 'man', 'woman', 'boy', 'girl',
  'pria', 'wanita', 'laki-laki', 'perempuan', 'anak', 'wajah', 'face'
];

const MOCK_LABELS = [
  { name_id: 'Meja', box_2d: [540, 250, 820, 740], confidence: 0.94 },
  { name_id: 'Laptop', box_2d: [380, 390, 560, 610], confidence: 0.91 },
  { name_id: 'Gelas', box_2d: [470, 660, 600, 750], confidence: 0.88 },
  { name_id: 'Kursi', box_2d: [520, 80, 880, 240], confidence: 0.84 },
  { name_id: 'Pintu', box_2d: [220, 780, 820, 940], confidence: 0.82 },
];

const LIVE_WS_BASE =
  'wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent';

const state = {
  stereo: true,
  cameraReady: false,
  dashVisible: true,
  scanningLive: false,
  scanningMock: false,
  busyVision: false,
  scanTimer: null,
  // Real Gemini Live WebSocket session
  liveActive: false,
  liveWs: null,
  liveSetupDone: false,
  liveFrameTimer: null,
  liveMicStream: null,
  liveAudioCtx: null,
  liveProcessor: null,
  livePlayCtx: null,
  liveNextPlayTime: 0,
  liveUserText: '',
  liveAiText: '',
  // Consent & settings
  pendingActionAfterConsent: null,
  hasConsent: localStorage.getItem(STORAGE_KEYS.consent) === '1',
  apiKey: localStorage.getItem(STORAGE_KEYS.apiKey) || '',
  model: localStorage.getItem(STORAGE_KEYS.model) || 'gemini-4-hydrogen',
  liveModel: localStorage.getItem(STORAGE_KEYS.liveModel) || 'gemini-3.8-live',
  intervalSec: Math.max(1.0, Number(localStorage.getItem(STORAGE_KEYS.interval) || '1.5')),
  // Labels & head tracking
  labels: [],
  nextLabelId: 1,
  headYaw: 0,
  headPitch: 0,
  dashBaseYaw: 0,
  dashBasePitch: 0,
  // Gaze dwell clicker
  gazeAction: null,
  gazeStartMs: 0,
  gazeTriggered: false,
};

const DWELL_MS = 1500;
const RING_CIRCUMFERENCE = 69.1;

const els = {
  video: document.getElementById('cameraVideo'),
  snapCanvas: document.getElementById('snapCanvas'),
  viewport: document.getElementById('viewport'),
  eyeLeft: document.getElementById('eyeLeft'),
  canvasLeft: document.getElementById('canvasLeft'),
  canvasRight: document.getElementById('canvasRight'),
  labelsLeft: document.getElementById('labelsLeft'),
  labelsRight: document.getElementById('labelsRight'),
  dashboards: document.querySelectorAll('[data-dashboard]'),
  dwellRings: document.querySelectorAll('[data-dwell-ring]'),
  badges: document.querySelectorAll('[data-badge]'),
  badgeTexts: document.querySelectorAll('[data-badge-text]'),
  transcripts: document.querySelectorAll('[data-transcript]'),
  tUsers: document.querySelectorAll('[data-t-user]'),
  tAis: document.querySelectorAll('[data-t-ai]'),
  statusPill: document.getElementById('statusPill'),
  btnStartCam: document.getElementById('btnStartCam'),
  btnToggleDash: document.getElementById('btnToggleDash'),
  btnView: document.getElementById('btnView'),
  btnSettings: document.getElementById('btnSettings'),
  consentModal: document.getElementById('consentModal'),
  btnConsentAccept: document.getElementById('btnConsentAccept'),
  btnConsentDecline: document.getElementById('btnConsentDecline'),
  settingsModal: document.getElementById('settingsModal'),
  inputApiKey: document.getElementById('inputApiKey'),
  selectModel: document.getElementById('selectModel'),
  selectLiveModel: document.getElementById('selectLiveModel'),
  inputInterval: document.getElementById('inputInterval'),
  btnSettingsSave: document.getElementById('btnSettingsSave'),
  btnSettingsClose: document.getElementById('btnSettingsClose'),
  btnResetConsent: document.getElementById('btnResetConsent'),
};

function setStatus(msg) {
  els.statusPill.textContent = msg;
  console.log('[Labels]', msg);
}

function setTranscript(userText, aiText) {
  const visible = Boolean(userText || aiText);
  els.transcripts.forEach((box) => box.classList.toggle('visible', visible));
  els.tUsers.forEach((el) => { el.textContent = userText ? `Anda: ${userText}` : ''; });
  els.tAis.forEach((el) => { el.textContent = aiText ? `Gemini: ${aiText}` : ''; });
}

function updateUi() {
  const showBadge = state.scanningLive || state.liveActive;
  const badgeLabel = state.liveActive
    ? 'Gemini Live aktif · Melihat & Mendengar'
    : 'Gemini sedang melihat';
  els.badges.forEach((b) => b.classList.toggle('active', showBadge));
  els.badgeTexts.forEach((t) => { t.textContent = badgeLabel; });

  els.dashboards.forEach((dash) => {
    dash.classList.toggle('hidden-dash', !state.dashVisible);
    const btnLive = dash.querySelector('[data-action="live"]');
    const btnScan = dash.querySelector('[data-action="scan"]');
    const btnMock = dash.querySelector('[data-action="mock"]');
    if (btnLive) {
      btnLive.classList.toggle('active', state.liveActive);
      btnLive.textContent = state.liveActive
        ? '⏹️ Hentikan Gemini Live'
        : '✨ Gemini Live (Suara + Kamera)';
    }
    if (btnScan) {
      btnScan.classList.toggle('active-toggle', state.scanningLive);
      btnScan.textContent = state.scanningLive ? '⏹️ Stop Label' : '👁️ Pindai Label';
    }
    if (btnMock) {
      btnMock.classList.toggle('active-toggle', state.scanningMock);
      btnMock.textContent = state.scanningMock ? '⏹️ Stop Contoh' : '🏷️ Mode Contoh';
    }
  });

  els.btnView.textContent = state.stereo ? 'Stereo VR' : 'Layar Penuh';
  els.btnToggleDash.textContent = state.dashVisible ? 'Sembunyi Dasbor' : 'Buka Dasbor VR';
}

// --- Camera & Gyroscope ---

async function startCameraAndSensors() {
  try {
    setStatus('Meminta izin kamera belakang...');
    const stream = await navigator.mediaDevices.getUserMedia({
      video: {
        facingMode: { ideal: 'environment' },
        width: { ideal: 1280 },
        height: { ideal: 720 },
      },
      audio: false,
    });
    els.video.srcObject = stream;
    await els.video.play();
    state.cameraReady = true;

    if (typeof DeviceOrientationEvent !== 'undefined' &&
        typeof DeviceOrientationEvent.requestPermission === 'function') {
      try {
        await DeviceOrientationEvent.requestPermission();
      } catch (e) {
        console.warn('[Labels] Gyroscope permission skipped:', e);
      }
    }
    window.addEventListener('deviceorientation', onDeviceOrientation, true);
    recenterDashboard();

    els.btnStartCam.style.display = 'none';
    setStatus('Kamera aktif. Tatap tombol di Dasbor VR atau tap layar!');
    requestAnimationFrame(renderLoop);
  } catch (err) {
    setStatus('Izin kamera ditolak/gagal: ' + err.message);
  }
}

function onDeviceOrientation(e) {
  if (typeof e.alpha === 'number') state.headYaw = e.alpha;
  if (typeof e.beta === 'number') state.headPitch = e.beta;
}

function recenterDashboard() {
  state.dashBaseYaw = state.headYaw;
  state.dashBasePitch = state.headPitch;
}

function angleDelta(a, b) {
  let d = a - b;
  while (d > 180) d -= 360;
  while (d < -180) d += 360;
  return d;
}

// --- Render loop + Gaze-Dwell VR Clicker ---

function renderLoop(now) {
  if (state.cameraReady && els.video.readyState >= 2) {
    drawEye(els.canvasLeft);
    if (state.stereo) drawEye(els.canvasRight);
    renderLabels();
  }
  updateDashboardPosition();
  updateGazeHover(now);
  requestAnimationFrame(renderLoop);
}

function updateDashboardPosition() {
  if (!state.dashVisible) return;
  // Gentle head-pan parallax so the user can aim the center reticle at any button by moving their head!
  const dYaw = Math.max(-28, Math.min(28, angleDelta(state.headYaw, state.dashBaseYaw)));
  const dPitch = Math.max(-22, Math.min(22, angleDelta(state.headPitch, state.dashBasePitch)));
  const offsetX = dYaw * 4.5;
  const offsetY = dPitch * 3.8;
  els.dashboards.forEach((d) => {
    d.style.transform = `translate(calc(-50% + ${offsetX.toFixed(1)}px), ${offsetY.toFixed(1)}px)`;
  });
}

function updateGazeHover(now) {
  if (!state.dashVisible || els.consentModal.classList.contains('open') || els.settingsModal.classList.contains('open')) {
    clearGazeHover();
    return;
  }
  const eyeRect = els.eyeLeft.getBoundingClientRect();
  const cx = eyeRect.left + eyeRect.width / 2;
  const cy = eyeRect.top + eyeRect.height / 2;

  const leftDash = els.eyeLeft.querySelector('[data-dashboard]');
  const buttons = leftDash ? [...leftDash.querySelectorAll('.vr-btn')] : [];
  let hoveredAction = null;

  for (const btn of buttons) {
    const r = btn.getBoundingClientRect();
    if (cx >= r.left && cx <= r.right && cy >= r.top && cy <= r.bottom) {
      hoveredAction = btn.dataset.action;
      break;
    }
  }

  // Highlight matching button in BOTH eyes
  document.querySelectorAll('.vr-btn').forEach((b) => {
    b.classList.toggle('gaze-hover', hoveredAction && b.dataset.action === hoveredAction);
  });

  if (!hoveredAction) {
    clearGazeHover();
    return;
  }

  if (state.gazeAction !== hoveredAction) {
    state.gazeAction = hoveredAction;
    state.gazeStartMs = now;
    state.gazeTriggered = false;
  }

  const elapsed = now - state.gazeStartMs;
  const progress = Math.min(1, elapsed / DWELL_MS);
  const offset = RING_CIRCUMFERENCE * (1 - progress);
  els.dwellRings.forEach((c) => { c.style.strokeDashoffset = offset.toFixed(1); });

  if (progress >= 1 && !state.gazeTriggered) {
    state.gazeTriggered = true;
    handleVrAction(hoveredAction);
  }
}

function clearGazeHover() {
  state.gazeAction = null;
  state.gazeTriggered = false;
  els.dwellRings.forEach((c) => { c.style.strokeDashoffset = String(RING_CIRCUMFERENCE); });
}

function drawEye(canvas) {
  const rect = canvas.getBoundingClientRect();
  const w = Math.max(1, Math.round(rect.width));
  const h = Math.max(1, Math.round(rect.height));
  if (canvas.width !== w || canvas.height !== h) {
    canvas.width = w;
    canvas.height = h;
  }
  const ctx = canvas.getContext('2d');
  const vw = els.video.videoWidth || 1280;
  const vh = els.video.videoHeight || 720;
  const scale = Math.max(w / vw, h / vh);
  const dw = vw * scale;
  const dh = vh * scale;
  ctx.drawImage(els.video, (w - dw) / 2, (h - dh) / 2, dw, dh);
}

// --- Snapshot capture (<=768px, JPEG 0.6, in-memory only) ---

function captureSnapshotBase64(maxEdge = 768) {
  if (!state.cameraReady || els.video.readyState < 2) return null;
  const vw = els.video.videoWidth || 1280;
  const vh = els.video.videoHeight || 720;
  const scale = Math.min(1, maxEdge / Math.max(vw, vh));
  const tw = Math.max(16, Math.round(vw * scale));
  const th = Math.max(16, Math.round(vh * scale));
  els.snapCanvas.width = tw;
  els.snapCanvas.height = th;
  const ctx = els.snapCanvas.getContext('2d');
  ctx.drawImage(els.video, 0, 0, tw, th);
  const dataUrl = els.snapCanvas.toDataURL('image/jpeg', 0.6);
  return dataUrl.split(',')[1] || null;
}

// --- Real Gemini Live API WebSocket (gemini-3.8-live: Bidirectional Audio + Live Camera) ---

async function startGeminiLive() {
  if (state.liveActive) {
    stopGeminiLive();
    return;
  }
  if (!navigator.onLine) {
    setStatus('Tidak ada internet untuk Gemini Live.');
    return;
  }
  if (!state.apiKey) {
    setStatus('Masukkan Gemini API Key di Pengaturan dulu.');
    openSettings();
    return;
  }

  try {
    setStatus('Menghubungkan Gemini Live (mikrofon + kamera)...');
    state.liveUserText = '';
    state.liveAiText = '';
    setTranscript('', 'Menghubungkan ke Gemini Live...');

    // 1. Open microphone stream (16 kHz mono)
    const micStream = await navigator.mediaDevices.getUserMedia({
      audio: {
        channelCount: 1,
        sampleRate: 16000,
        echoCancellation: true,
        noiseSuppression: true,
        autoGainControl: true,
      },
      video: false,
    });
    state.liveMicStream = micStream;

    // 2. Audio playback context (24 kHz Gemini Live output)
    const AudioCtx = window.AudioContext || window.webkitAudioContext;
    state.livePlayCtx = new AudioCtx({ sampleRate: 24000 });
    if (state.livePlayCtx.state === 'suspended') await state.livePlayCtx.resume();
    state.liveNextPlayTime = state.livePlayCtx.currentTime;

    // 3. Connect WebSocket to Gemini Live API
    const wsUrl = `${LIVE_WS_BASE}?key=${encodeURIComponent(state.apiKey)}`;
    const ws = new WebSocket(wsUrl);
    state.liveWs = ws;
    state.liveActive = true;
    state.liveSetupDone = false;
    updateUi();

    ws.onopen = () => {
      const setupMsg = {
        setup: {
          model: `models/${state.liveModel}`,
          generationConfig: {
            responseModalities: ['AUDIO'],
          },
          inputAudioTranscription: {},
          outputAudioTranscription: {},
          systemInstruction: {
            parts: [{
              text: 'Kamu adalah asisten VR vbams berbahasa Indonesia yang ramah, ringkas, dan jelas. ' +
                'Kamu melihat ruangan nyata pengguna lewat kamera VR passthrough. Jawab singkat (1-3 kalimat) ' +
                'dalam Bahasa Indonesia. Jangan pernah menebak nama orang; sebut manusia sebagai "orang" saja.'
            }],
          },
        },
      };
      ws.send(JSON.stringify(setupMsg));
    };

    ws.onmessage = async (event) => {
      let text = event.data;
      if (text instanceof Blob) text = await text.text();
      try {
        const msg = JSON.parse(text);
        handleLiveServerMessage(msg);
      } catch (e) {
        console.warn('[Labels] Live parse error:', e);
      }
    };

    ws.onerror = () => {
      setStatus('Koneksi Gemini Live gagal. Periksa API Key / jaringan.');
      stopGeminiLive();
    };

    ws.onclose = (ev) => {
      if (state.liveActive) {
        setStatus(`Gemini Live berakhir (${ev.code}).`);
        stopGeminiLive();
      }
    };

    // 4. Stream microphone PCM16 chunks once setupComplete arrives
    state.liveAudioCtx = new AudioCtx({ sampleRate: 16000 });
    const src = state.liveAudioCtx.createMediaStreamSource(micStream);
    const proc = state.liveAudioCtx.createScriptProcessor(4096, 1, 1);
    proc.onaudioprocess = (e) => {
      if (!state.liveActive || !state.liveSetupDone || !state.liveWs || state.liveWs.readyState !== WebSocket.OPEN) return;
      const input = e.inputBuffer.getChannelData(0);
      const pcm = floatTo16BitPcm(input, state.liveAudioCtx.sampleRate, 16000);
      const b64 = bytesToBase64(pcm);
      state.liveWs.send(JSON.stringify({
        realtimeInput: {
          audio: { mimeType: 'audio/pcm;rate=16000', data: b64 },
        },
      }));
    };
    src.connect(proc);
    proc.connect(state.liveAudioCtx.destination);
    state.liveProcessor = proc;

    // 5. Send 1 camera frame every 2 seconds while Live is active so Gemini sees the room
    state.liveFrameTimer = setInterval(() => {
      if (!state.liveActive || !state.liveSetupDone || !state.liveWs || state.liveWs.readyState !== WebSocket.OPEN) return;
      const b64 = captureSnapshotBase64(512);
      if (!b64) return;
      state.liveWs.send(JSON.stringify({
        realtimeInput: {
          video: { mimeType: 'image/jpeg', data: b64 },
        },
      }));
    }, 2000);
  } catch (err) {
    setStatus('Gagal memulai Gemini Live: ' + err.message);
    stopGeminiLive();
  }
}

function handleLiveServerMessage(msg) {
  if (msg.setupComplete) {
    state.liveSetupDone = true;
    setStatus('Gemini Live aktif — langsung bicara dalam Bahasa Indonesia!');
    setTranscript('', 'Gemini Live siap. Silakan bicara sekarang!');
    return;
  }

  const sc = msg.serverContent;
  if (!sc) return;

  if (sc.interrupted) {
    interruptLivePlayback();
  }

  if (sc.inputTranscription && sc.inputTranscription.text) {
    state.liveUserText += sc.inputTranscription.text;
    setTranscript(state.liveUserText.trim(), state.liveAiText.trim());
  }

  if (sc.outputTranscription && sc.outputTranscription.text) {
    state.liveAiText += sc.outputTranscription.text;
    setTranscript(state.liveUserText.trim(), state.liveAiText.trim());
  }

  const parts = sc.modelTurn?.parts || [];
  for (const p of parts) {
    if (p.inlineData && p.inlineData.mimeType && p.inlineData.mimeType.startsWith('audio/pcm') && p.inlineData.data) {
      playPcm24kBase64(p.inlineData.data);
    }
  }

  if (sc.turnComplete) {
    state.liveUserText = '';
    state.liveAiText = '';
  }
}

function interruptLivePlayback() {
  if (state.livePlayCtx) {
    try { state.livePlayCtx.close(); } catch {}
    const AudioCtx = window.AudioContext || window.webkitAudioContext;
    state.livePlayCtx = new AudioCtx({ sampleRate: 24000 });
    state.liveNextPlayTime = state.livePlayCtx.currentTime;
  }
  setStatus('Suara Gemini dipotong. Silakan bicara.');
}

function stopGeminiLive() {
  state.liveActive = false;
  state.liveSetupDone = false;
  if (state.liveFrameTimer) { clearInterval(state.liveFrameTimer); state.liveFrameTimer = null; }
  if (state.liveWs) { try { state.liveWs.close(); } catch {} state.liveWs = null; }
  if (state.liveProcessor) { try { state.liveProcessor.disconnect(); } catch {} state.liveProcessor = null; }
  if (state.liveAudioCtx) { try { state.liveAudioCtx.close(); } catch {} state.liveAudioCtx = null; }
  if (state.livePlayCtx) { try { state.livePlayCtx.close(); } catch {} state.livePlayCtx = null; }
  if (state.liveMicStream) {
    state.liveMicStream.getTracks().forEach((t) => t.stop());
    state.liveMicStream = null;
  }
  updateUi();
}

function floatTo16BitPcm(float32, srcRate, dstRate) {
  const ratio = srcRate / dstRate;
  const outLen = Math.max(1, Math.floor(float32.length / ratio));
  const out = new Uint8Array(outLen * 2);
  for (let i = 0; i < outLen; i++) {
    const sample = Math.max(-1, Math.min(1, float32[Math.floor(i * ratio)] || 0));
    const s16 = sample < 0 ? sample * 0x8000 : sample * 0x7fff;
    out[i * 2] = s16 & 0xff;
    out[i * 2 + 1] = (s16 >> 8) & 0xff;
  }
  return out;
}

function bytesToBase64(bytes) {
  let bin = '';
  for (let i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
  return btoa(bin);
}

function playPcm24kBase64(b64) {
  if (!state.livePlayCtx) return;
  const bin = atob(b64);
  const len = Math.floor(bin.length / 2);
  if (len <= 0) return;
  const buffer = state.livePlayCtx.createBuffer(1, len, 24000);
  const ch = buffer.getChannelData(0);
  for (let i = 0; i < len; i++) {
    const lo = bin.charCodeAt(i * 2);
    const hi = bin.charCodeAt(i * 2 + 1);
    let val = (hi << 8) | lo;
    if (val >= 0x8000) val -= 0x10000;
    ch[i] = val / 32768;
  }
  const src = state.livePlayCtx.createBufferSource();
  src.buffer = buffer;
  src.connect(state.livePlayCtx.destination);
  const startAt = Math.max(state.livePlayCtx.currentTime, state.liveNextPlayTime);
  src.start(startAt);
  state.liveNextPlayTime = startAt + buffer.duration;
}

// --- Structured Vision Labels (box_2d 0..1000, dedupe, 8s TTL) ---

function sanitizeName(raw) {
  if (!raw || typeof raw !== 'string') return '';
  const clean = raw.trim().slice(0, 32);
  const lower = clean.toLowerCase();
  for (const alias of PERSON_ALIASES) {
    if (lower === alias || lower.startsWith(alias + ' ')) return 'Orang';
  }
  return clean;
}

function validateDetections(rawObj) {
  if (!rawObj || !Array.isArray(rawObj.labels)) return [];
  const valid = [];
  for (const item of rawObj.labels) {
    if (!item || !Array.isArray(item.box_2d) || item.box_2d.length !== 4) continue;
    const [ymin, xmin, ymax, xmax] = item.box_2d.map(Number);
    const conf = Number(item.confidence);
    if (!Number.isFinite(conf) || conf < 0.55 || conf > 1.0) continue;
    if ([ymin, xmin, ymax, xmax].some((n) => !Number.isFinite(n) || n < 0 || n > 1000)) continue;
    if (ymin >= ymax || xmin >= xmax) continue;
    const name = sanitizeName(item.name_id);
    if (!name) continue;
    valid.push({ name_id: name, box_2d: [ymin, xmin, ymax, xmax], confidence: conf });
  }
  valid.sort((a, b) => b.confidence - a.confidence);
  return valid.slice(0, 5);
}

function upsertLabels(detections) {
  const now = performance.now();
  for (const d of detections) {
    const u = ((d.box_2d[1] + d.box_2d[3]) * 0.5) / 1000;
    const v = ((d.box_2d[0] + d.box_2d[2]) * 0.5) / 1000;
    let existing = state.labels.find((l) =>
      Math.hypot(l.u - u, l.v - v) < 0.14 ||
      (l.name.toLowerCase() === d.name_id.toLowerCase() && Math.hypot(l.u - u, l.v - v) < 0.30)
    );
    if (existing) {
      existing.name = d.name_id;
      existing.u = existing.u * 0.4 + u * 0.6;
      existing.v = existing.v * 0.4 + v * 0.6;
      existing.yawAnchor = state.headYaw;
      existing.pitchAnchor = state.headPitch;
      existing.updatedAt = now;
      existing.confidence = Math.max(existing.confidence, d.confidence);
    } else {
      state.labels.push({
        id: state.nextLabelId++,
        name: d.name_id, u, v,
        yawAnchor: state.headYaw, pitchAnchor: state.headPitch,
        updatedAt: now, confidence: d.confidence,
      });
    }
  }
  if (state.labels.length > 5) {
    state.labels.sort((a, b) => b.updatedAt - a.updatedAt);
    state.labels = state.labels.slice(0, 5);
  }
}

function renderLabels() {
  const now = performance.now();
  const ttlMs = 8000;
  state.labels = state.labels.filter((l) => now - l.updatedAt < ttlMs);
  renderLabelLayer(els.labelsLeft, now, ttlMs);
  if (state.stereo) renderLabelLayer(els.labelsRight, now, ttlMs);
}

function renderLabelLayer(layer, now, ttlMs) {
  const activeIds = new Set(state.labels.map((l) => String(l.id)));
  [...layer.children].forEach((child) => {
    if (!activeIds.has(child.dataset.id)) child.remove();
  });
  for (const l of state.labels) {
    let el = layer.querySelector(`[data-id="${l.id}"]`);
    if (!el) {
      el = document.createElement('div');
      el.className = 'vr-label';
      el.dataset.id = String(l.id);
      el.innerHTML = `<div class="vr-label-card"></div><div class="vr-label-stem"></div><div class="vr-label-dot"></div>`;
      layer.appendChild(el);
    }
    el.firstChild.textContent = l.name;
    const dYaw = angleDelta(state.headYaw, l.yawAnchor);
    const dPitch = angleDelta(state.headPitch, l.pitchAnchor);
    const xPct = Math.max(6, Math.min(94, l.u * 100 + dYaw * 1.1));
    const yPct = Math.max(18, Math.min(88, l.v * 100 + dPitch * 0.9));
    const remaining = ttlMs - (now - l.updatedAt);
    const alpha = remaining < 1200 ? Math.max(0, remaining / 1200) : 1;
    el.style.left = `${xPct}%`;
    el.style.top = `${yPct}%`;
    el.style.opacity = alpha.toFixed(2);
  }
}

async function runGeminiVisionScan() {
  if (state.busyVision || !state.scanningLive) return;
  if (!navigator.onLine) { setStatus('Tidak ada koneksi internet.'); return; }
  if (!state.apiKey) { stopScanning(); openSettings(); return; }
  const b64 = captureSnapshotBase64(768);
  if (!b64) return;

  state.busyVision = true;
  const t0 = performance.now();
  try {
    const url = `https://generativelanguage.googleapis.com/v1beta/models/${encodeURIComponent(state.model)}:generateContent`;
    const body = {
      contents: [{
        role: 'user',
        parts: [
          {
            text: 'Identifikasi maksimal 5 benda paling menonjol di ruangan pada gambar ini. ' +
              'Gunakan nama benda singkat Bahasa Indonesia (contoh: Meja, Gelas, Laptop, Kursi, Pintu). ' +
              'PENTING: Jika ada manusia, selalu beri nama "Orang" saja, JANGAN menebak nama pribadi. ' +
              'Kembalikan JSON dengan box_2d [ymin, xmin, ymax, xmax] ternormalisasi 0 sampai 1000 dan confidence 0.0 sampai 1.0.'
          },
          { inlineData: { mimeType: 'image/jpeg', data: b64 } },
        ],
      }],
      generationConfig: {
        temperature: 0.2,
        responseMimeType: 'application/json',
        responseSchema: {
          type: 'OBJECT',
          properties: {
            labels: {
              type: 'ARRAY',
              items: {
                type: 'OBJECT',
                properties: {
                  name_id: { type: 'STRING' },
                  box_2d: { type: 'ARRAY', items: { type: 'INTEGER' } },
                  confidence: { type: 'NUMBER' },
                },
                required: ['name_id', 'box_2d', 'confidence'],
              },
            },
          },
          required: ['labels'],
        },
      },
    };
    const res = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'x-goog-api-key': state.apiKey },
      body: JSON.stringify(body),
    });
    if (!res.ok) {
      setStatus(res.status === 429 ? 'Kuota Gemini penuh (429).' : `Error Gemini HTTP ${res.status}`);
      return;
    }
    const data = await res.json();
    const text = data?.candidates?.[0]?.content?.parts?.[0]?.text || '';
    const valid = validateDetections(JSON.parse(text));
    upsertLabels(valid);
    setStatus(`Label Gemini aktif (${valid.length} benda, ${Math.round(performance.now() - t0)} ms)`);
  } catch (err) {
    setStatus('Gagal memindai: ' + err.message);
  } finally {
    state.busyVision = false;
  }
}

function startLiveScanning() {
  stopScanning();
  if (!state.apiKey) { openSettings(); return; }
  state.scanningLive = true;
  updateUi();
  setStatus('Memindai label benda dengan Gemini...');
  runGeminiVisionScan();
  state.scanTimer = setInterval(runGeminiVisionScan, Math.max(1000, state.intervalSec * 1000));
}

function startMockScanning() {
  stopScanning();
  state.scanningMock = true;
  updateUi();
  setStatus('Mode Contoh aktif (offline, 5 label).');
  upsertLabels(MOCK_LABELS);
  state.scanTimer = setInterval(() => upsertLabels(MOCK_LABELS), 3000);
}

function stopScanning() {
  state.scanningLive = false;
  state.scanningMock = false;
  if (state.scanTimer) { clearInterval(state.scanTimer); state.scanTimer = null; }
  updateUi();
}

// --- Unified VR Dashboard Action Handler (works with Gaze-Dwell, Tap, or Direct Click) ---

function requireConsentThen(actionFn) {
  if (state.hasConsent) {
    actionFn();
    return;
  }
  state.pendingActionAfterConsent = actionFn;
  els.consentModal.classList.add('open');
}

function handleVrAction(action) {
  if (!state.cameraReady && action !== 'hideDash') {
    startCameraAndSensors();
    return;
  }
  switch (action) {
    case 'live':
      if (state.liveActive) stopGeminiLive();
      else requireConsentThen(startGeminiLive);
      break;
    case 'scan':
      if (state.scanningLive) { stopScanning(); setStatus('Pindai label dihentikan.'); }
      else requireConsentThen(startLiveScanning);
      break;
    case 'mock':
      if (state.scanningMock) { stopScanning(); setStatus('Mode Contoh dihentikan.'); }
      else startMockScanning();
      break;
    case 'interrupt':
      interruptLivePlayback();
      break;
    case 'hideDash':
      state.dashVisible = false;
      updateUi();
      setStatus('Dasbor VR disembunyikan. Tap layar untuk memunculkan lagi.');
      break;
  }
}

// Click on any VR dashboard button directly (works outside VR too)
document.querySelectorAll('.vr-btn').forEach((btn) => {
  btn.addEventListener('click', (e) => {
    e.stopPropagation();
    handleVrAction(btn.dataset.action);
  });
});

// Tap anywhere on the VR viewport (like Cardboard trigger button):
// - If gazing at a VR button -> click it immediately!
// - If dashboard is hidden -> bring it back & recenter it!
els.viewport.addEventListener('click', () => {
  if (!state.cameraReady) return;
  if (state.gazeAction) {
    handleVrAction(state.gazeAction);
    return;
  }
  if (!state.dashVisible) {
    state.dashVisible = true;
    recenterDashboard();
    updateUi();
    setStatus('Dasbor VR dibuka di depan Anda.');
  }
});

// --- Outer controls & Modals ---

function openSettings() {
  els.inputApiKey.value = state.apiKey;
  els.selectModel.value = state.model;
  els.selectLiveModel.value = state.liveModel;
  els.inputInterval.value = String(state.intervalSec);
  els.settingsModal.classList.add('open');
}

els.btnStartCam.addEventListener('click', startCameraAndSensors);
els.btnToggleDash.addEventListener('click', () => {
  state.dashVisible = !state.dashVisible;
  if (state.dashVisible) recenterDashboard();
  updateUi();
});
els.btnView.addEventListener('click', () => {
  state.stereo = !state.stereo;
  els.viewport.className = state.stereo ? 'stereo' : 'mono';
  updateUi();
});
els.btnSettings.addEventListener('click', openSettings);
els.btnSettingsClose.addEventListener('click', () => els.settingsModal.classList.remove('open'));
els.btnSettingsSave.addEventListener('click', () => {
  state.apiKey = els.inputApiKey.value.trim();
  state.model = els.selectModel.value;
  state.liveModel = els.selectLiveModel.value;
  state.intervalSec = Math.max(1.0, Number(els.inputInterval.value) || 1.5);
  localStorage.setItem(STORAGE_KEYS.apiKey, state.apiKey);
  localStorage.setItem(STORAGE_KEYS.model, state.model);
  localStorage.setItem(STORAGE_KEYS.liveModel, state.liveModel);
  localStorage.setItem(STORAGE_KEYS.interval, String(state.intervalSec));
  els.settingsModal.classList.remove('open');
  setStatus('Pengaturan tersimpan di HP Anda.');
});
els.btnResetConsent.addEventListener('click', () => {
  state.hasConsent = false;
  localStorage.removeItem(STORAGE_KEYS.consent);
  stopScanning();
  stopGeminiLive();
  setStatus('Persetujuan kamera/mikrofon direset.');
});
els.btnConsentAccept.addEventListener('click', () => {
  state.hasConsent = true;
  localStorage.setItem(STORAGE_KEYS.consent, '1');
  els.consentModal.classList.remove('open');
  const next = state.pendingActionAfterConsent;
  state.pendingActionAfterConsent = null;
  if (next) next();
});
els.btnConsentDecline.addEventListener('click', () => {
  state.pendingActionAfterConsent = null;
  els.consentModal.classList.remove('open');
  setStatus('Dibatalkan. Anda tetap bisa memakai Mode Contoh (offline).');
});

updateUi();
