# GammaDeck

A modern dark-studio Windows tool for screen **gamma, tone, color, curves, and monitor sharpness**, with profiles, global hotkeys, and a tray quick panel.
The main use case: switching to a brighter "night" profile with one key so dark games (e.g. Escape from Tarkov) become visible, and back again.

UI in **English and Turkish** (switchable, defaults to the system language).

## Features

- **Profile strips with game artwork:** every profile is a strip with its game's picture (Steam's 3840×1240 artwork, your own file, or the Windows wallpaper for profiles without a game); the open one holds the editor, with a live curve that shows what happens to dark, mid and bright areas
- **Your order:** drag a strip by its grip, or use the arrows
- **Forgiving editing:** unsaved edits are marked, can be discarded, and come back with *Undo* after switching or deleting a profile
- **Light & Tone:** Gamma, Exposure, Brightness, Contrast, Black Point, Black Level, White Level, Shadows, and Highlights (with inline numeric entry and double-click / right-click reset)
- **Color & Filters:** Color Temperature (Kelvin), Green–Magenta tint, Hue/Strength tint, Saturation, Black & White, and Colorblind correction (Protanopia, Deuteranopia, Tritanopia)
- **Tone Curves & Per-Channel Tuning:** Interactive RGB / R / G / B monotone cubic curve editor + per-channel Gamma / Brightness / Contrast
- **Monitor Sharpness (DDC/CI):** Reads and adjusts hardware monitor sharpness over `dxva2.dll` (VCP `0x87`) on supported displays
- **Before / After Preview:** Built-in test pattern, custom image loading, or one-click screen capture with a draggable split slider (the screen shows its original colors while you compare) and quick presets (*Default, Night, Vivid, Warm, Cinema, Daylight*)
- **Tray Quick Panel:** Left-click the tray icon for instant profile switching, **Screen Dim** (0–80%), and **Eye Care** (4200 K) overlay, and an auto-switch toggle
- **Profiles, Hotkeys & Auto-Switch:** Per-monitor or all-monitor profiles with global hotkeys (defaults: `Ctrl+Alt+1`, `Ctrl+Alt+2`; reset: `Ctrl+Alt+0`) and automatic foreground app/game switching (`EscapeFromTarkov.exe`, restores previous colors on Alt-Tab); pick a running game from a list instead of looking for its exe
- **Installer & automatic updates:** new versions are downloaded outside of games, verified by SHA-256 and installed while you are away (can be turned off)
- **Safe Lifecycle:** Original gamma ramps, color matrix, and DDC/CI sharpness are restored on exit and on crashes, and are remembered even if the process is killed; optional 2.5 s re-apply and `GdiIcmGammaRange` / HDR detection

Profiles and settings are stored in `%AppData%\GammaDeck\config.json`.

## How it works / anti-cheat

GammaDeck uses standard Windows APIs only:
- `GetDeviceGammaRamp` / `SetDeviceGammaRamp` (GDI) for tone and white-balance LUTs
- `MagSetFullscreenColorEffect` (Windows Magnification API, same mechanism as built-in Windows color filters) for Saturation, Black & White, and Colorblind matrices
- `GetVCPFeatureAndVCPFeatureReply` / `SetVCPFeature` (`dxva2.dll` DDC/CI) for hardware sharpness
- `GetForegroundWindow` + `CreateToolhelp32Snapshot` when auto-profile switching is enabled (never opens a handle to game processes; the list of running games uses `EnumWindows` and the same snapshot)

Game artwork: with *Get game artwork from Steam* on (default), the game or profile name is sent to Steam's public store search, and the picture is downloaded from Steam once and kept in `%AppData%\GammaDeck\covers`. Turn it off in Options to stay offline; artwork Steam already stored on this PC is still used.

It does **not** inject into, hook, overlay, or read memory of game processes. (No warranty: every game's rules are its own.)

## Windows gamma range limit

By default Windows rejects ramps that deviate too far from linear, so strong settings may fail ("Windows rejected this ramp").
Setting this registry value removes the limit:

```
HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM
GdiIcmGammaRange (DWORD) = 256
```

GammaDeck shows a notice when the value is missing and offers a button that sets it through a UAC prompt. It never changes it silently. Sign out or restart Windows afterwards.

## Limitations

- **HDR:** gamma ramps have no effect while Windows HDR is on. GammaDeck shows a notice; turn HDR off for that display.
- **Saturation / B&W / Colorblind:** use the Windows desktop compositor color filter (`Magnification.dll`), which applies across all monitors and requires windowed / borderless mode in games (exclusive fullscreen bypasses it).
- **DDC/CI Sharpness:** laptop internal panels and monitors with DDC/CI disabled in their OSD do not respond.
- Some exclusive-fullscreen games reset the gamma ramp; keep "Re-apply every 2.5 s" enabled or use borderless windowed mode.

## Download / SmartScreen

Get `GammaDeck-Setup-x.y.z.exe` from [Releases](../../releases). It installs for your user only (no admin rights, no .NET install needed) and closes a running GammaDeck, including the older plain `GammaDeck.exe`, which you can delete afterwards. Your profiles are kept.
The X button keeps GammaDeck in the tray; exit from the tray menu.
The installer is not code-signed, so Windows SmartScreen may say *"Windows protected your PC / unknown publisher"*. Click **More info → Run anyway**, or build it yourself.

## Build

Requires the .NET 10 SDK.

```
dotnet build src/GammaDeck/GammaDeck.csproj
dotnet test tests/GammaDeck.Tests/GammaDeck.Tests.csproj
dotnet publish src/GammaDeck/GammaDeck.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o publish
ISCC.exe installer\GammaDeck.iss
```

The last step needs [Inno Setup 6](https://jrsoftware.org/isinfo.php) and writes the installer to `installer-output`.

To publish a version, raise `<Version>` in `GammaDeck.csproj` and merge to `main`: GitHub Actions builds the installer and creates the release if that version has none yet. Pushing a `v*` tag works too.
Set the `GAMMADECK_DATA` environment variable to a folder to run a build with its own settings next to the installed app.

---

## Türkçe

**GammaDeck**, ekranın **gama, ton, renk, eğri ve monitör keskinliği** ayarlarını yöneten; profiller, genel kısayollar ve tepsi hızlı paneli sunan modern koyu temalı bir Windows aracıdır. Asıl amaç: Escape from Tarkov gibi karanlık oyunlarda tek tuşla daha aydınlık bir "gece" profiline geçmek.

- **Oyun görselli profil şeritleri:** Her profil, oyununun görseliyle bir şerittir (Steam'in 3840×1240 görseli, kendi dosyanız ya da oyunsuz profillerde Windows duvar kağıdı). Açık olan şerit ayarları ve canlı eğriyi içerir; sıralama sürükleyerek değişir. "Oyun görsellerini Steam'den getir" açıkken oyun ya da profil adı Steam'in açık aramasına gönderilir; Seçenekler'den kapatabilirsiniz.
- **Tepsi Hızlı Paneli:** Tepsi simgesine sol tıklayarak profiller arası hızlı geçiş yapabilir, **Ekran Karartma (%0–80)** ve **Göz Koruma (4200 K)** açabilirsiniz.
- **Nasıl çalışır / anti-cheat:** Ton/gama için Windows GDI `SetDeviceGammaRamp`, doygunluk/renk körlüğü için Windows Büyütme API'si (`Magnification.dll`), keskinlik için DDC/CI (`dxva2.dll`) kullanır. Uygulama/oyun algılama aktifken yalnızca ön plandaki pencerenin `.exe` adını (`GetForegroundWindow` + `CreateToolhelp32Snapshot`) okur; oyun process'ine handle açmaz, enjeksiyon veya bellek okuma yapmaz.
- **Profiller, kısayollar ve otomatik geçiş:** Varsayılan `Ctrl+Alt+1` (Masaüstü), `Ctrl+Alt+2` (Tarkov Gece), `Ctrl+Alt+0` (sıfırla). Her profile uygulama/oyun adı (örn. `EscapeFromTarkov.exe`) bağlanabilir, oyun açıksa listeden tek tıkla seçilir; Alt-Tab ile çıkıldığında önceki renkler otomatik geri yüklenir. Ayarlar `%AppData%\GammaDeck\config.json` içindedir.
- **GdiIcmGammaRange:** Windows güçlü eğrileri varsayılan olarak reddeder. `HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM` altında `GdiIcmGammaRange` = 256 (DWORD) bu sınırı kaldırır. Uygulama bunu sessizce yapmaz; yönetici onayı (UAC) isteyen bir buton sunar.
- **HDR:** HDR açıkken gama eğrisi etkisizdir; uygulama uyarı gösterir.
- **Kurulum ve güncelleme:** [Releases](../../releases) sayfasındaki `GammaDeck-Setup-x.y.z.exe` yönetici izni istemeden kurar, profilleriniz korunur. Yeni sürümler oyun dışında indirilir, SHA-256 ile doğrulanır ve siz bilgisayar başında değilken kurulur (Seçenekler'den kapatılabilir). X düğmesi uygulamayı tepside tutar; çıkış tepsi menüsündedir.
- **SmartScreen:** Kurulum dosyası imzalı olmadığı için "Windows bilgisayarınızı korudu / bilinmeyen yayımcı" uyarısı çıkabilir: **Ek bilgi → Yine de çalıştır**.
- Uygulama kapanırken veya çökerken orijinal ekran renklerini, renk matrisini ve monitör keskinliğini geri yükler.

## License

[MIT](LICENSE)
