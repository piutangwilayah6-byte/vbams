# Panduan Deploy vbams ke TestFlight (Tanpa Mac)

Panduan ini memakai **GitHub Actions (`macos-15`)** untuk build Unity + Xcode di cloud dan langsung mengunggah **vbams** ke **TestFlight**, sehingga Anda tinggal klik **Install** di iPhone 11.

---

## 1. Persiapan Akun (Sekali Saja)

1. **Akun Apple Developer Program** (\$99/tahun) — login di [developer.apple.com](https://developer.apple.com) dan [appstoreconnect.apple.com](https://appstoreconnect.apple.com).
2. **Daftarkan Bundle ID** milik Anda di *Certificates, Identifiers & Profiles → Identifiers* (contoh: `com.namaanda.vbams`).
3. **Buat App Record** di *App Store Connect → My Apps → + New App* dengan nama **vbams** dan Bundle ID tersebut.
4. **Siapkan 3 kredensial Apple** (semua bisa dibuat dari browser / OpenSSL tanpa Mac):
   - **Apple Distribution Certificate (`.p12`)**: buat CSR via OpenSSL (`openssl req -new -newkey rsa:2048 -nodes -keyout dist.key -out dist.csr`), upload CSR ke *Apple Developer → Certificates → Apple Distribution*, download `.cer`, lalu gabung jadi `.p12`:
     ```sh
     openssl x509 -in distribution.cer -inform DER -out dist.pem -outform PEM
     openssl pkcs12 -export -inkey dist.key -in dist.pem -out dist.p12 -passout pass:PASSWORD_ANDA
     base64 -w 0 dist.p12 > dist.p12.b64
     ```
   - **App Store Provisioning Profile (`.mobileprovision`)**: buat di *Apple Developer → Profiles → App Store Connect*, pilih Bundle ID `vbams` & sertifikat di atas, download, lalu encode base64:
     ```sh
     base64 -w 0 vbams.mobileprovision > profile.b64
     ```
   - **App Store Connect API Key (`.p8`)**: buka *App Store Connect → Users and Access → Integrations → App Store Connect API → Generate API Key* (role **App Manager**). Catat **Key ID**, **Issuer ID**, dan encode file `AuthKey_XXXX.p8` ke base64:
     ```sh
     base64 -w 0 AuthKey_XXXX.p8 > asc_key.b64
     ```
5. **Lisensi Unity Personal (Gratis)**:
   - Ambil file aktivasi `.ulf` (atau akun Unity Serial) untuk Unity `6000.6.8f1`, lalu simpan isinya ke secret `UNITY_LICENSE`.

---

## 2. Tambahkan GitHub Secrets

Push folder `vbams` ke repository GitHub Anda, lalu buka **Settings → Secrets and variables → Actions → New repository secret** dan tambahkan:

| Secret | Isi |
|---|---|
| `UNITY_LICENSE` | Isi file lisensi `.ulf` Unity Personal (atau pakai `UNITY_SERIAL`, `UNITY_EMAIL`, `UNITY_PASSWORD`) |
| `APPLE_TEAM_ID` | 10 karakter Team ID dari *developer.apple.com → Membership details* |
| `APPLE_CERTIFICATE_BASE64` | Isi `dist.p12.b64` |
| `APPLE_CERTIFICATE_PASSWORD` | Password `.p12` yang Anda buat |
| `APPLE_PROVISIONING_PROFILE_BASE64` | Isi `profile.b64` |
| `ASC_KEY_ID` | Key ID dari App Store Connect API |
| `ASC_ISSUER_ID` | Issuer ID dari App Store Connect API |
| `ASC_API_KEY_BASE64` | Isi `asc_key.b64` |

---

## 3. Jalankan Build & Upload ke TestFlight

1. Buka tab **Actions** di repository GitHub Anda.
2. Pilih workflow **Build & Upload vbams iOS to TestFlight**.
3. Klik **Run workflow**, isi:
   - `version`: `1.0.0`
   - `build_number`: `1` *(naikkan jadi `2`, `3`, dst. setiap kali upload ulang)*
   - `bundle_id`: Bundle ID milik Anda (misal `com.namaanda.vbams`)
4. Tunggu proses selesai (~20–35 menit pada build pertama karena download Unity `6000.6.8f1`; build berikutnya lebih cepat karena cache `Library`).
5. Setelah sukses, build akan muncul di **App Store Connect → TestFlight** (proses Apple biasanya 5–15 menit), lalu bisa langsung di-download lewat aplikasi **TestFlight** di iPhone 11 Anda!

---

## 4. Cara Memasukkan Gemini API Key Secara Aman di iPhone 11

API key Gemini **tidak** dimasukkan ke build TestFlight. Karena `vbams` mengaktifkan *iOS File Sharing* (`UIFileSharingEnabled = true`), Anda cukup menaruh file konfigurasi langsung dari iPhone 11:

1. Buka aplikasi **Files (File)** di iPhone 11.
2. Masuk ke **Di iPhone Saya (On My iPhone) → vbams**.
3. Taruh file bernama **`vbams_gemini_local.json`** berisi:
   ```json
   {
     "VisionModel": "gemini-4-hydrogen",
     "LiveModel": "gemini-3.8-live",
     "TokenServerUrl": "",
     "LocalApiKey": "ISI_GEMINI_API_KEY_ANDA"
   }
   ```
   *(Atau isi `TokenServerUrl` jika Anda menjalankan `Tools/vbams-token-server/server.mjs` di VPS/server Anda.)*
4. Buka ulang **vbams**, pilih demo **Label Benda**, setujui layar izin kamera, dan mulai memindai!
