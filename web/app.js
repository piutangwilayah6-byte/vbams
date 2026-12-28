// vbams Web/PWA — Stereo Cardboard VR Passthrough + Gemini Vision Labels + Voice Q&A
// Works on iPhone 11 (Safari) and Android (Chrome) with zero Mac/PC/Unity required.

const STORAGE_KEYS = {
  apiKey: 'vbams_gemini_api_key',
  model: 'vbams_gemini_model',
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

const state = {
  stereo: true,
  cameraReady: false,
  scanningLive: false,
  scanningMock: false,
  busyVision: false,
  scanTimer: null,
  hasConsent: localStorage.getItem(STORAGE_KEYS.consent) === '1',
  apiKey: localStorage.getItem(STORAGE_KEYS.apiKey) || '',
  model: localStorage.getItem(STORAGE_KEYS.model) || 'gemini-4-hydrogen',
  intervalSec: Math.max(1.0, Number(localStorage.getItem(STORAGE_KEYS.interval) || '1.5')),
  labels: [], // { id, name, u, v, yawAnchor, pitchAnchor, updatedAt, confidence }
  nextLabelId: 1,
  headYaw: 0,
  headPitch: 0,
  recording: false,
  recognition: null,
};

const els = {
  video: document.getElementById('cameraVideo'),
  snapCanvas: document.getElementById('snapCanvas'),
  viewport: document.getElementById('viewport'),
  canvasLeft: document.getElementById('canvasLeft'),
  canvasRight: document.getElementById('canvasRight'),
  labelsLeft: document.getElementById('labelsLeft'),
  labelsRight: document.getElementById('labelsRight'),
  badges: document.querySelectorAll('[data-badge]'),
  transcripts: document.querySelectorAll('[data-transcript]'),
  tUsers: document.querySelectorAll('[data-t-user]'),
  tAis: document.querySelectorAll('[data-t-ai]'),
  statusPill: document.getElementById('statusPill'),
  btnStartCam: document.getElementById('btnStartCam'),
  btnScan: document.getElementById('btnScan'),
  btnMock: document.getElementById('btnMock'),
  btnTalk: document.getElementById('btnTalk'),
  btnView: document.getElementById('btnView'),
  btnSettings: document.getElementById('btnSettings'),
  consentModal: document.getElementById('consentModal'),
  btnConsentAccept: document.getElementById('btnConsentAccept'),
  btnConsentDecline: document.getElementById('btnConsentDecline'),
  settingsModal: document.getElementById('settingsModal'),
  inputApiKey: document.getElementById('inputApiKey'),
  selectModel: document.getElementById('selectModel'),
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

function updateButtons() {
  els.btnScan.textContent = state.scanningLive ? 'Berhenti' : 'Pindai Gemini';
  els.btnScan.className = state.scanningLive ? 'btn btn-danger' : 'btn btn-primary';
  els.btnMock.textContent = state.scanningMock ? 'Stop Contoh' : 'Mode Contoh';
  els.btnMock.className = state.scanningMock ? 'btn btn-active' : 'btn';
  els.btnView.textContent = state.stereo ? 'Stereo VR' : 'Layar Penuh';
  els.badges.forEach((b) => b.classList.toggle('active', state.scanningLive));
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

    // Request iOS 13+ gyroscope permission if available
    if (typeof DeviceOrientationEvent !== 'undefined' &&
        typeof DeviceOrientationEvent.requestPermission === 'function') {
      try {
        await DeviceOrientationEvent.requestPermission();
      } catch (e) {
        console.warn('[Labels] Gyroscope permission skipped:', e);
      }
    }
    window.addEventListener('deviceorientation', onDeviceOrientation, true);

    els.btnStartCam.style.display = 'none';
    els.btnScan.style.display = '';
    els.btnMock.style.display = '';
    els.btnTalk.style.display = '';
    setStatus('Kamera aktif. Pilih Mode Contoh atau Pindai Gemini.');
    requestAnimationFrame(renderLoop);
  } catch (err) {
    setStatus('Izin kamera ditolak atau tidak tersedia: ' + err.message);
  }
}

function onDeviceOrientation(e) {
  if (typeof e.alpha === 'number') state.headYaw = e.alpha;
  if (typeof e.beta === 'number') state.headPitch = e.beta;
}

function angleDelta(a, b) {
  let d = a - b;
  while (d > 180) d -= 360;
  while (d < -180) d += 360;
  return d;
}

function renderLoop() {
  if (state.cameraReady && els.video.readyState >= 2) {
    drawEye(els.canvasLeft);
    if (state.stereo) drawEye(els.canvasRight);
    renderLabels();
  }
  requestAnimationFrame(renderLoop);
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

function captureSnapshotBase64() {
  if (!state.cameraReady || els.video.readyState < 2) return null;
  const vw = els.video.videoWidth || 1280;
  const vh = els.video.videoHeight || 720;
  const maxEdge = 768;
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

// --- Label validation, privacy sanitization, dedupe, 8s TTL ---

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
        name: d.name_id,
        u,
        v,
        yawAnchor: state.headYaw,
        pitchAnchor: state.headPitch,
        updatedAt: now,
        confidence: d.confidence,
      });
    }
  }
  // Keep at most 5 newest labels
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

    // Gentle gyroscope parallax so labels stay anchored toward the real object direction as head turns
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

// --- Gemini Vision API ---

async function runGeminiVisionScan() {
  if (state.busyVision || !state.scanningLive) return;
  if (!navigator.onLine) {
    setStatus('Tidak ada koneksi internet.');
    return;
  }
  if (!state.apiKey) {
    stopScanning();
    setStatus('Masukkan Gemini API Key di Pengaturan terlebih dahulu.');
    openSettings();
    return;
  }
  const b64 = captureSnapshotBase64();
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
      headers: {
        'Content-Type': 'application/json',
        'x-goog-api-key': state.apiKey,
      },
      body: JSON.stringify(body),
    });

    if (!res.ok) {
      if (res.status === 401 || res.status === 403) {
        setStatus('API key Gemini ditolak (401/403). Periksa di Pengaturan.');
      } else if (res.status === 429) {
        setStatus('Kuota Gemini API penuh (429). Coba lagi sebentar.');
      } else {
        setStatus(`Error Gemini HTTP ${res.status}`);
      }
      return;
    }

    const data = await res.json();
    const text = data?.candidates?.[0]?.content?.parts?.[0]?.text || '';
    const parsed = JSON.parse(text);
    const valid = validateDetections(parsed);
    upsertLabels(valid);
    const ms = Math.round(performance.now() - t0);
    setStatus(`Gemini aktif — ${valid.length} label (${ms} ms)`);
  } catch (err) {
    setStatus('Gagal membaca respons Gemini: ' + err.message);
  } finally {
    state.busyVision = false;
  }
}

function startLiveScanning() {
  stopScanning();
  if (!state.apiKey) {
    setStatus('Atur Gemini API Key dulu di tombol Pengaturan.');
    openSettings();
    return;
  }
  state.scanningLive = true;
  updateButtons();
  setStatus('Memindai ruangan dengan Gemini...');
  runGeminiVisionScan();
  state.scanTimer = setInterval(runGeminiVisionScan, Math.max(1000, state.intervalSec * 1000));
}

function startMockScanning() {
  stopScanning();
  state.scanningMock = true;
  updateButtons();
  setStatus('Mode Contoh aktif (offline, 5 label Bahasa Indonesia).');
  upsertLabels(MOCK_LABELS);
  state.scanTimer = setInterval(() => upsertLabels(MOCK_LABELS), 3000);
}

function stopScanning() {
  state.scanningLive = false;
  state.scanningMock = false;
  if (state.scanTimer) {
    clearInterval(state.scanTimer);
    state.scanTimer = null;
  }
  updateButtons();
}

// --- Push-to-Talk Voice Q&A (Bahasa Indonesia + Interrupt) ---

function stopSpeechOutput() {
  if ('speechSynthesis' in window) {
    window.speechSynthesis.cancel();
  }
}

function speakIndonesian(text) {
  if (!('speechSynthesis' in window) || !text) return;
  stopSpeechOutput();
  const utter = new SpeechSynthesisUtterance(text);
  utter.lang = 'id-ID';
  utter.rate = 1.02;
  window.speechSynthesis.speak(utter);
}

async function askGeminiWithQuestion(question) {
  if (!question.trim()) return;
  setTranscript(question, 'Menunggu jawaban Gemini...');
  if (!state.apiKey) {
    setTranscript(question, 'Atur Gemini API Key dulu di Pengaturan.');
    return;
  }
  const b64 = state.hasConsent ? captureSnapshotBase64() : null;
  const parts = [
    {
      text: 'Kamu adalah asisten VR vbams berbahasa Indonesia. Jawab singkat (1-3 kalimat) dan jelas ' +
        'tentang pertanyaan pengguna berikut berdasarkan ruangan yang terlihat. Jangan menebak nama orang.\nPertanyaan: ' + question,
    },
  ];
  if (b64) parts.push({ inlineData: { mimeType: 'image/jpeg', data: b64 } });

  try {
    const url = `https://generativelanguage.googleapis.com/v1beta/models/${encodeURIComponent(state.model)}:generateContent`;
    const res = await fetch(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'x-goog-api-key': state.apiKey },
      body: JSON.stringify({ contents: [{ role: 'user', parts }] }),
    });
    if (!res.ok) {
      setTranscript(question, `Gagal menghubungi Gemini (HTTP ${res.status}).`);
      return;
    }
    const data = await res.json();
    const answer = data?.candidates?.[0]?.content?.parts?.[0]?.text?.trim() || 'Maaf, saya belum bisa menjawab.';
    setTranscript(question, answer);
    speakIndonesian(answer);
    setStatus('Gemini selesai menjawab.');
  } catch (err) {
    setTranscript(question, 'Terjadi gangguan jaringan saat bertanya ke Gemini.');
  }
}

function startPushToTalk() {
  stopSpeechOutput(); // Interrupt ongoing Gemini speech immediately
  const SpeechRec = window.SpeechRecognition || window.webkitSpeechRecognition;
  if (!SpeechRec) {
    const typed = window.prompt('Browser ini tidak mendukung suara langsung. Ketik pertanyaan Bahasa Indonesia untuk Gemini:');
    if (typed) askGeminiWithQuestion(typed);
    return;
  }
  if (state.recording) return;
  const rec = new SpeechRec();
  rec.lang = 'id-ID';
  rec.interimResults = true;
  rec.maxAlternatives = 1;
  let finalTranscript = '';

  rec.onstart = () => {
    state.recording = true;
    els.btnTalk.classList.add('recording');
    els.btnTalk.textContent = 'Mendengarkan...';
    setStatus('Silakan bicara dalam Bahasa Indonesia...');
  };
  rec.onresult = (ev) => {
    let interim = '';
    for (let i = ev.resultIndex; i < ev.results.length; i++) {
      const t = ev.results[i][0].transcript;
      if (ev.results[i].isFinal) finalTranscript += t;
      else interim += t;
    }
    setTranscript((finalTranscript + interim).trim(), '');
  };
  rec.onerror = (ev) => {
    setStatus('Error mikrofon: ' + ev.error);
  };
  rec.onend = () => {
    state.recording = false;
    els.btnTalk.classList.remove('recording');
    els.btnTalk.textContent = 'Tahan Tanya';
    if (finalTranscript.trim()) askGeminiWithQuestion(finalTranscript.trim());
  };

  state.recognition = rec;
  rec.start();
}

function endPushToTalk() {
  if (state.recognition && state.recording) {
    state.recognition.stop();
  }
}

// --- Settings & Event Wiring ---

function openSettings() {
  els.inputApiKey.value = state.apiKey;
  els.selectModel.value = state.model;
  els.inputInterval.value = String(state.intervalSec);
  els.settingsModal.classList.add('open');
}

els.btnStartCam.addEventListener('click', startCameraAndSensors);

els.btnScan.addEventListener('click', () => {
  if (state.scanningLive) {
    stopScanning();
    setStatus('Pemindaian dihentikan. Tidak ada gambar yang dikirim.');
    return;
  }
  if (!state.hasConsent) {
    els.consentModal.classList.add('open');
    return;
  }
  startLiveScanning();
});

els.btnMock.addEventListener('click', () => {
  if (state.scanningMock) {
    stopScanning();
    setStatus('Mode Contoh dihentikan.');
  } else {
    startMockScanning();
  }
});

els.btnTalk.addEventListener('pointerdown', (e) => { e.preventDefault(); startPushToTalk(); });
els.btnTalk.addEventListener('pointerup', endPushToTalk);
els.btnTalk.addEventListener('pointercancel', endPushToTalk);

els.btnView.addEventListener('click', () => {
  state.stereo = !state.stereo;
  els.viewport.className = state.stereo ? 'stereo' : 'mono';
  updateButtons();
});

els.btnSettings.addEventListener('click', openSettings);
els.btnSettingsClose.addEventListener('click', () => els.settingsModal.classList.remove('open'));
els.btnSettingsSave.addEventListener('click', () => {
  state.apiKey = els.inputApiKey.value.trim();
  state.model = els.selectModel.value;
  state.intervalSec = Math.max(1.0, Number(els.inputInterval.value) || 1.5);
  localStorage.setItem(STORAGE_KEYS.apiKey, state.apiKey);
  localStorage.setItem(STORAGE_KEYS.model, state.model);
  localStorage.setItem(STORAGE_KEYS.interval, String(state.intervalSec));
  els.settingsModal.classList.remove('open');
  setStatus('Pengaturan tersimpan di browser lokal.');
});

els.btnResetConsent.addEventListener('click', () => {
  state.hasConsent = false;
  localStorage.removeItem(STORAGE_KEYS.consent);
  stopScanning();
  setStatus('Persetujuan kamera direset.');
});

els.btnConsentAccept.addEventListener('click', () => {
  state.hasConsent = true;
  localStorage.setItem(STORAGE_KEYS.consent, '1');
  els.consentModal.classList.remove('open');
  startLiveScanning();
});

els.btnConsentDecline.addEventListener('click', () => {
  els.consentModal.classList.remove('open');
  setStatus('Pengiriman kamera dibatalkan. Anda tetap bisa memakai Mode Contoh.');
});

updateButtons();
