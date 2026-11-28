# Veloce Browser

Veloce is a fast, lightweight, ad-blocking desktop web browser for Windows 10 and Windows 11. It is built on .NET Framework 4.8 (already included in Windows) and powered by the Microsoft Edge WebView2 (Chromium) engine, with built-in **uBlock Origin Lite (Manifest V3)** ad blocking and an automatic 100-domain fallback ad & tracker blocker.

## Features

- **Zero Installation Required**: Download the release artifact `.zip`, extract it, and double-click `Veloce.exe`.
- **Automatic Ad Blocking**: Comes pre-bundled with uBlock Origin Lite (MV3) plus a built-in 100-domain ad/tracker network filter fallback.
- **Full Tab Management**: Open new tabs, close tabs (X button, middle-click, or `Ctrl+W`), switch tabs, and reopen closed tabs (`Ctrl+Shift+T`).
- **Low Memory Footprint**: Shares a single WebView2 environment across all tabs and automatically suspends silent background tabs after 5 minutes of inactivity.
- **Persistent Sessions**: Saves your logins and cookies in `%LOCALAPPDATA%\Veloce\UserData` and downloads files directly to your Windows `Downloads` folder.
- **Smart Address Bar**: Automatically opens URLs or searches with DuckDuckGo.

## Keyboard Shortcuts

- `Ctrl + T`: New tab
- `Ctrl + W`: Close current tab
- `Ctrl + Shift + T`: Reopen last closed tab
- `Ctrl + Tab` / `Ctrl + Shift + Tab`: Next / Previous tab
- `Ctrl + L` or `F6`: Focus address bar
- `F5`: Reload page
- `Esc`: Stop loading
- `Alt + Left` / `Alt + Right`: Back / Forward
- `Ctrl + Plus` / `Ctrl + Minus` / `Ctrl + 0`: Zoom in, Zoom out, Reset zoom
