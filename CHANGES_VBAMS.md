# Perubahan vbams (berdasarkan CardboardXR / Extruded Reality)

Proyek ini adalah build pribadi **vbams** untuk iPhone 11 berbasis repositori open-source
[CardboardXR](https://github.com/brenpoly/CardboardXR) dengan lisensi **Apache License 2.0**.
File `LICENSE` dan `THIRD_PARTY_NOTICES.md` dipertahankan sesuai ketentuan lisensi.

## Ringkasan Perubahan

### 1. Ekstensi Core & Konfigurasi Build (Minimal)
- `Assets/_Project/Scripts/Stereo/PassthroughController.cs`: mengekspos properti *read-only* `CameraTexture`, `ArCamera`, `FrustumCenter`, `FrustumSize`, dan `HasImage` agar demo `Labels` mengambil snapshot dari kamera ARKit yang sama tanpa membuka kamera kedua.
- `Assets/_Project/Scripts/Stereo/StereoRig.cs`: menambah `RenderScale` dan `SetRenderScale(float)` untuk degradasi resolusi otomatis saat thermal state iPhone 11 meningkat.
- `Assets/_Project/Scripts/Interaction/GazePointer.cs`: menambah `SuppressHold` agar menahan tombol push-to-talk tidak memicu aksi recenter 1 detik.
- `Assets/_Project/Scripts/UI/M3Icons.cs`: menambah ikon Material `label`, `mic`, `mic_off`, `visibility_off`, dan `warning`.
- `Assets/Editor/ProjectBootstrap/ProjectSetup.cs` & `IosProMotion.cs`: mengubah nama aplikasi menjadi `vbams`, bundle ID placeholder `com.example.vbams`, serta izin kamera (`NSCameraUsageDescription`) dan mikrofon (`NSMicrophoneUsageDescription`) dalam Bahasa Indonesia.
- `Assets/Plugins/iOS/VbamsAudioSession.mm`: plugin iOS native untuk konfigurasi `AVAudioSession` (`PlayAndRecord`, `DefaultToSpeaker`, `AllowBluetooth`) dan deteksi interupsi audio.
- `.gitignore`: mengabaikan `Assets/StreamingAssets/vbams_gemini_local.json` dan `.env` token server agar API key tidak pernah ter-commit.

### 2. Demo Baru: `Labels` (`Assets/_Project/Demos/Labels/`)
- `Editor/LabelsSetup.cs`: pendaftaran demo `Label Benda` (`id: labels`, `SixDof=On`, `Passthrough=On`, `Hands=Off`, `ScanSurfaces=true`).
- `Scripts/LabelsConfig.cs`: konfigurasi terpusat model Gemini (`gemini-4-hydrogen` untuk vision terstruktur, `gemini-3.8-live` untuk suara Live API), ambang batas, dan anggaran performa iPhone 11.
- `Scripts/LabelModels.cs`: logika murni (parser & validator JSON ketat, sanitasi privasi `"Orang"`, konversi `box_2d` ke sinar kamera, deduplikasi IoU + jarak 3D, smoothing, kedaluwarsa 8 detik, kebijakan termal, dan data contoh offline).
- `Scripts/LabelCardView.cs`: kartu label 3D kontras tinggi, billboard yaw-only, dengan titik & batang penanda ke benda.
- `Scripts/GeminiVisionClient.cs`: snapshot kamera ARKit ≤768px JPEG kualitas 60 di memori (tanpa simpan ke disk), maksimal 1 fps, pemanggilan REST `generateContent` dengan `responseSchema` ketat.
- `Scripts/GeminiLiveVoiceClient.cs`: klien WebSocket Gemini Live API push-to-talk (mikrofon hanya aktif saat tombol ditahan), transkrip pertanyaan & jawaban Bahasa Indonesia, pemutaran audio 24 kHz, dan barge-in interrupt.
- `Scripts/LabelsDemo.cs`: layar persetujuan kamera Bahasa Indonesia, indikator `"Gemini sedang melihat"`, tombol `"Pindai"` / `"Berhenti"`, `"Mode Contoh"` (offline), `"Tahan untuk Tanya Gemini"`, serta pemantauan termal iPhone 11.
- `Tests/LabelsTests.cs`: unit test EditMode untuk seluruh logika murni.

### 3. Template Backend Ephemeral Token
- `Tools/vbams-token-server/`: server Node.js tanpa dependensi eksternal untuk menerbitkan ephemeral token Gemini Live API (`/v1beta/auth_tokens`).

## Catatan Privasi
Berbeda dengan CardboardXR asli yang sepenuhnya offline, fitur Gemini di demo `Labels` mengirim snapshot kamera (maks. 1 frame/detik) dan suara push-to-talk ke server Google Gemini **hanya** setelah pengguna menyetujui layar persetujuan Bahasa Indonesia dan selama mode aktif. Gambar tidak disimpan ke HP maupun server oleh aplikasi, dan tidak ada pengenalan wajah.
