# Veloce Browser 2.0

Veloce 2.0 is a fast, lightweight, privacy-hardened desktop web browser for Windows 10 and Windows 11. Built on .NET Framework 4.8 and powered by Microsoft Edge WebView2 (Chromium), it features a modern hideable left sidebar, instant local UI (`https://app.browser/`), built-in **uBlock Origin Lite (Manifest V3)** ad blocking with a 100-domain fallback filter, and Brave-style security and privacy protections.

## What's New in Version 2.0

- **Modern Left Sidebar (`ui/sidebar.html`)**: Resizable (200–400px, default 260px), collapsible (`Ctrl+Shift+B`), and reveals automatically as a smooth slide-in overlay when your cursor touches the far-left 6px edge of the window.
- **Pinned & Vertical Tabs**: Pin favorite sites as square favicon tiles, reorder tabs with drag-and-drop, mute/unmute audio directly from the tab icon, and use full right-click tab actions.
- **Instant Search Engine Switcher**: Switch anytime between **Google** (default), **Yandex**, and **Brave Search** from the sidebar address bar, the New Tab page, or Settings.
- **Brave-Like Privacy & Security**:
  - **uBlock Origin Lite (MV3)** + 100-domain fallback blocker
  - **Strict Tracking Prevention** & third-party tracking cookie blocking
  - **HTTPS-First Mode** with `ui/warning.html` interceptor for unencrypted HTTP sites
  - **Strict Certificate Validation** (never allows invalid certificates automatically)
  - **Microsoft Defender SmartScreen** phishing and malware protection
  - **WebRTC IP Leak Protection** & **Global Privacy Control (`Sec-GPC: 1`)**
  - **Pop-up Blocking**, custom per-site permission prompts (notifications blocked by default), and dangerous download warnings (`.exe`, `.msi`, `.bat`, `.cmd`, `.ps1`, `.vbs`, `.scr`)
  - **InPrivate Windows (`Ctrl+Shift+N`)** with purple accent theme and zero history/cookie retention
- **Edge-Quality PDF Viewer**: Full Edge PDF toolbar, `Ctrl+O` file open dialog, drag-and-drop PDF opening from File Explorer, and command-line `"Open with"` support.

## Keyboard Shortcuts

- `Ctrl + T`: New tab
- `Ctrl + W`: Close current tab
- `Ctrl + Shift + T`: Reopen closed tab
- `Ctrl + Tab` / `Ctrl + Shift + Tab`: Next / Previous tab
- `Ctrl + 1` … `Ctrl + 8`: Switch to tab 1–8 (`Ctrl + 9` for last tab)
- `Ctrl + L`: Focus address bar (reveals sidebar overlay if hidden)
- `Ctrl + Shift + B`: Show / Hide left sidebar
- `Ctrl + Shift + N`: New Private Window
- `Ctrl + O`: Open local PDF or web file
- `Ctrl + Shift + Delete`: Clear browsing data
- `F5` or `Ctrl + R`: Reload page (`Esc` stops loading)
- `Alt + Left` / `Alt + Right`: Back / Forward
- `Ctrl + Plus` / `Ctrl + Minus` / `Ctrl + 0`: Zoom in, Zoom out, Reset zoom
- `F11`: Browser fullscreen
- `F12`: Open DevTools
