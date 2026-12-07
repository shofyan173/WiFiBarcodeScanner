# WiFi Barcode Scanner

Project source untuk dua aplikasi yang bekerja pada jaringan WiFi lokal:

- **AndroidScanner**: aplikasi Android dengan CameraX + Google ML Kit, pemindaian berkelanjutan, dan pengiriman barcode melalui TCP.
- **WindowsReceiver**: aplikasi Windows WPF yang menerima banyak koneksi HP, menampilkan tabel scan, ekspor CSV, dan mode keyboard.

## Struktur project

Folder `AndroidScanner`, `WindowsReceiver`, dan `.github` berada langsung di root repository. Jika mengunggah ZIP, gunakan nama **`WiFiBarcodeScanner.zip`** dan ekstrak isinya ke root repository GitHub.

## Build melalui GitHub Actions

Buka tab **Actions**:
- `WiFiBarcodeScanner - Android APK` untuk APK Android.
- `WiFiBarcodeScanner - Windows EXE` untuk aplikasi Windows.
- `WiFiBarcodeScanner - Build All` untuk membangun keduanya sekaligus.

Hasil build diunduh dari bagian **Artifacts** pada workflow yang selesai.

## Build Android manual

- JDK 17
- Android SDK Platform 35
- Gradle 8.9
- Buka folder `AndroidScanner` di Android Studio atau jalankan `gradle assembleDebug`.
- APK: `AndroidScanner/app/build/outputs/apk/debug/app-debug.apk`

## Build Windows manual

- Windows 7 SP1 atau lebih baru
- .NET Framework 4.7.2 runtime di komputer tujuan
- Visual Studio Build Tools / MSBuild dan NuGet restore
- Jalankan: `msbuild WindowsReceiver/WiFiBarcodeReceiver.csproj /restore /p:Configuration=Release /p:Platform=AnyCPU`
- Output: `WindowsReceiver/bin/Release/WiFiBarcodeReceiver.exe`

Aplikasi Windows ditargetkan ke .NET Framework 4.7.2 agar dapat berjalan di Windows 7 SP1 dan versi Windows berikutnya. Komputer tujuan harus memiliki .NET Framework 4.7.2 atau yang lebih baru.

## Protokol komunikasi

- TCP port: `5055`
- Format satu baris UTF-8: `SCAN<TAB>base64(barcode)<TAB>format<TAB>base64(nama-perangkat)<TAB>unixMillis<LF>`
- PC dan HP harus berada pada WiFi/LAN yang sama.
- Izinkan aplikasi Windows menerima koneksi masuk pada Windows Firewall untuk jaringan Private.
- Hindari WiFi Guest atau fitur AP/client isolation.

## Cara menghubungkan

1. Jalankan Windows Receiver.
2. Catat alamat IPv4 dan port `5055` yang tampil.
3. Masukkan IP PC dan port pada aplikasi Android.
4. Tekan **Hubungkan ke PC**.
5. Arahkan kamera belakang ke barcode.
6. Barcode yang terbaca akan otomatis dikirim ke daftar Windows.

## Catatan fitur

- Mendukung format barcode umum yang tersedia pada Google ML Kit: EAN-13, EAN-8, UPC-A, UPC-E, Code 128, Code 39, Code 93, Codabar, ITF, QR Code, Data Matrix, PDF417, dan Aztec.
- Pemindaian berkelanjutan dengan pembatasan duplikasi singkat agar satu kode tidak terkirim berulang pada setiap frame kamera.
- Mode keyboard mengetikkan hasil ke jendela aplikasi Windows yang sedang aktif. Pastikan kursor berada di kolom input yang benar.
- Pengujian nyata kamera, jaringan WiFi, dan kompatibilitas Windows 7 tetap perlu dilakukan pada perangkat sasaran.
