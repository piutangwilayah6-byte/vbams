# Cara Gratis Build & Install vbams di iPhone 11 (Tanpa Mac & Tanpa Akun Apple Developer)

Cukup butuh **1 secret gratis** (`UNITY_LICENSE` dari Unity Personal). Setelah itu, GitHub Actions akan mem-build **vbams** di cloud Mac dan langsung memberi **link download `.ipa`** di halaman **Releases**.

---

## Langkah 1 — Ambil Lisensi Unity Personal Gratis (Sekali Saja)
1. Buka tab **Actions** repo Anda:
   https://github.com/piutangwilayah6-byte/vbams/actions
2. Pilih workflow **`1. Get Unity License Request (.alf) — Gratis`** → klik **Run workflow**.
3. Setelah selesai, download artifact **`unity-activation-request-alf`** (isi file `.alf`).
4. Buka https://license.unity3d.com/manual (login akun Unity gratis), upload file `.alf` tadi, pilih **Unity Personal Edition**, lalu download file **`.ulf`** yang diberikan.
5. Buka file `.ulf` dengan text editor, salin **seluruh isinya**, lalu simpan ke GitHub Secret:
   - Buka: https://github.com/piutangwilayah6-byte/vbams/settings/secrets/actions
   - Klik **New repository secret**
   - Name: `UNITY_LICENSE`
   - Secret: *(tempel seluruh isi file `.ulf`)*

---

## Langkah 2 — Build & Dapatkan Link Download `vbams.ipa`
1. Buka tab **Actions**: https://github.com/piutangwilayah6-byte/vbams/actions
2. Pilih workflow **`2. Build vbams.ipa (Gratis — Tanpa Apple Developer)`** → klik **Run workflow**.
3. Tunggu ~20–35 menit. Setelah centang hijau, **link download langsung** otomatis muncul di:
   https://github.com/piutangwilayah6-byte/vbams/releases

---

## Langkah 3 — Install ke iPhone 11 (Pakai Apple ID Biasa)
1. Download file `vbams-v...-unsigned.ipa` dari halaman **Releases** di atas.
2. Install memakai **Sideloadly** (PC Windows + kabel USB + Apple ID biasa) atau **SideStore** (langsung dari iPhone).
3. Di iPhone 11:
   - Aktifkan **Developer Mode** (*Settings → Privacy & Security → Developer Mode*).
   - Percayai aplikasi di *Settings → General → VPN & Device Management*.
4. Masukkan Gemini API key dengan aman lewat aplikasi **Files** di iPhone 11 → **Di iPhone Saya → vbams → `vbams_gemini_local.json`**:
   ```json
   {
     "VisionModel": "gemini-4-hydrogen",
     "LiveModel": "gemini-3.8-live",
     "TokenServerUrl": "",
     "LocalApiKey": "ISI_GEMINI_API_KEY_ANDA"
   }
   ```
