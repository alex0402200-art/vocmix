# VoxMix - Mixer Karaoke untuk Windows 10

Mixer suara untuk karaoke: mic + musik + efek vokal digabung, lalu dikirim ke audio interface / soundcard.

## Fitur
- **Layar YouTube** besar di kiri (WebView2). Tempel tautan atau ketik judul lagu lalu Enter.
- **Jalur Musik**: Treble / Mid / Bass (slider), volume, mute. Sumber: file lokal (mp3, wav, dll) atau audio YouTube (loopback, eksperimental).
- **Jalur Mic**: Treble / Mid / Bass, **Kompres** (0-100%), volume, mute.
- **Mode FX**: Studio, Gema, Hall + volume efek.
- **Pilih Mic dan Keluar**: Otomatis (utamakan perangkat USB) atau pilih manual. Pilihan dan posisi slider tersimpan.
- Meter level hijau ke merah muda, lampu **CLIP**.

## Cara membuat file .exe lewat GitHub (tanpa install apa pun)
1. Buat repository baru di github.com (boleh Private).
2. Klik **Add file > Upload files**, lalu seret **semua isi folder ini** (folder `VoxMix`, folder `.github`, `README.md`, `.gitignore`). Klik **Commit changes**.
   - Kalau folder `.github` tidak ikut ter-upload (karena diawali titik), buat manual: **Add file > Create new file**, isi nama `.github/workflows/build.yml`, lalu salin isi file `build.yml` dari zip ini.
3. Buka tab **Actions**. Build jalan otomatis (sekitar 3-5 menit). Kalau tidak, pilih **Build VoxMix exe > Run workflow**.
4. Setelah centang hijau, klik run tersebut, lalu di bagian **Artifacts** unduh **VoxMix-win-x64**.
5. Ekstrak zip-nya. Jalankan **VoxMix.exe**. Tidak perlu install .NET.

Hasil: satu file exe (sekitar 70-100 MB), jalan di Windows 10 64-bit. RAM 8 GB dan i5 lebih dari cukup.

## Yang perlu ada di Windows
- **WebView2 Runtime** (untuk layar YouTube). Biasanya sudah ada di Windows 10 yang rutin update. Kalau layar YouTube kosong, pasang dari https://go.microsoft.com/fwlink/p/?LinkId=2124703
- Windows SmartScreen mungkin memperingatkan karena exe tidak ditandatangani. Klik **More info > Run anyway**.

## Cara pakai
1. Colok mixer / audio interface USB. Pakai **headphone**.
2. Pilih **Mic** dan **Keluar** (atau biarkan Otomatis), lalu klik **Mulai Mixer**.
3. Musik: klik **Buka file**, lalu **Putar**. Atau cari lagu karaoke di layar YouTube.
4. Atur slider. Mic bergerak di meter = terbaca.

## Audio YouTube ikut dicampur (eksperimental)
Windows memutar suara YouTube langsung ke output default, tidak lewat mixer. Mode "Audio YouTube (loopback)" menangkap suara itu lalu mencampurnya.
- Output aplikasi (**Keluar**) harus **berbeda** dari output default Windows. Kalau sama, aplikasi menolak (supaya tidak berdengung).
- Suara YouTube tetap terdengar juga di output default. Kecilkan atau matikan output default tersebut kalau tidak ingin terdengar dobel.
- Untuk hasil paling stabil, gunakan **File lokal** sebagai sumber musik.

## Catatan
- Latensi sekitar 70-120 ms (mode WASAPI shared). Cukup untuk karaoke, tapi terasa kalau menyanyi tanpa headphone.
- Mic stereo dari interface: centang **Mic mono** (default) kalau mic hanya masuk satu sisi.
- Format perangkat harus 32-bit float (standar Windows 10 untuk mode shared).

## Struktur
```
VoxMix/            kode aplikasi (C# WPF, NAudio, WebView2)
  Audio/           mesin audio: EQ, kompresor, efek, mixer
.github/workflows/ build otomatis jadi .exe
```
