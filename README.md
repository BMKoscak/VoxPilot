<div align="center">

<img src="./desktop/Assets/voxpilot.png" alt="VoxPilot Logo" width="112" height="112" />

# VoxPilot

### **The Next-Generation Local AI Voice OS & Windows Voice Access Alternative**

*Control your entire Windows PC, dictate seamlessly into any app, launch custom-nicknamed apps, compose emails, create folders & Google Docs, and hear lifelike human talkback in your own language—100% locally with zero API keys.*

[![Download One-Click Installer](https://img.shields.io/badge/⬇%20Download%20Installer-VoxPilot--Setup.exe-0EA5E9?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/BMKoscak/VoxPilot/releases/latest/download/VoxPilot-Setup.exe)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011-6366F1?style=for-the-badge&logo=windows&logoColor=white)](#)
[![Local AI](https://img.shields.io/badge/Local%20AI-Whisper%20INT8%20%2B%20Kokoro--82M-10B981?style=for-the-badge)](#)
[![License: MIT](https://img.shields.io/badge/License-MIT-F59E0B?style=for-the-badge)](./LICENSE)

<br />

<img src="./docs/assets/voxpilot-hero.jpg" alt="VoxPilot Glass Voice OS Showcase" width="100%" />

</div>

---

## Why VoxPilot?

Most desktop voice tools force an awkward tradeoff: either they rely on cloud subscriptions that stream your microphone 24/7, sound like 2005 robotic text-to-speech, or can't tell whether you want to **type a sentence** or **run a command**.

**VoxPilot 3.0** brings a modern, frosted-glass native **`.NET 9` WPF** experience to Windows—designed to run effortlessly even on **low-end 4–8 GB RAM laptops**:

- **✦ Ambient Agent Screen Glow** — Inspired by modern computer-use agents, your screen edges softly illuminate with an aurora halo and a floating **`✦ VoxPilot is opening Google Docs...`** pill whenever VoxPilot acts on your behalf.
- **🪟 Native Docked Windows Top Bar (or Dynamic Island Pill)** — Uses Win32 `SHAppBarMessage` to dock cleanly at the top of your monitor so maximized windows snap underneath, and `WS_EX_NOACTIVATE` so clicking bar controls **never steals focus** from your active window or blinking cursor.
- **🧠 Smart Context Engine (Knows When to Type vs. Act)** — Inspects `UIAutomation.FocusedElement` and Win32 carets live. Focus any text input, code editor, browser bar, or chat box and speak naturally to **auto-type** (with auto-capitalization, spoken punctuation, and *"Scratch that"* undo). Click outside a text box and speak naturally to control Windows.
- **🌐 Live Language-Morphing UI & Human Voice Sync** — Speak in any of **99 languages** in Auto-Detect mode (or pick a language): VoxPilot extracts Whisper's `<|lang|>` token in a single pass, **morphs its own UI labels into your language**, and replies in a **lifelike human voice in that same language**.
- **🎙 Real Human Voices, Not Robotic TTS** — Powered offline by **24 kHz `Kokoro-82M`** neural voices (*Heart, Michael, Bella, Liam, Nicole, Emma, George, Puck*) plus **25+ language natural neural voices**—complete with natural breath, warmth, and studio EQ.
- **🚀 Universal Voice Workflows** — Say *"Create a Google Doc"*, *"Write an email about Friday's launch"*, *"Make a new folder called Designs"*, *"Create a file notes.md"*, *"Open Notepad and write meeting recap"*, *"Show numbers"*, or *"Click Save"*.

---

## ⚡ One-Click Installation

1. Download **[VoxPilot-Setup.exe](https://github.com/BMKoscak/VoxPilot/releases/latest/download/VoxPilot-Setup.exe)** from the [Latest Release](https://github.com/BMKoscak/VoxPilot/releases/latest).
2. Run `VoxPilot-Setup.exe` and click **Install VoxPilot 3.0 →** *(clean user-space install into `%LocalAppData%\Programs\VoxPilot`—no UAC admin prompt required)*.
3. Speak naturally, or press **`Ctrl + Shift + Space`** anywhere in Windows to toggle **Listening ↔ Standby**.

---

## 🗣️ Voice Showcase — Do Anything With Your Voice

| Category | Example Voice Phrases (English & Multilingual) | What VoxPilot Does |
| :--- | :--- | :--- |
| **Smart Auto-Dictation** | *(Click any text box and speak naturally)* / `"Scratch that"` / `"New paragraph"` | Automatically types Unicode text into the focused input; `"Scratch that"` erases the last dictated phrase |
| **Apps & Voice Nicknames** | `"Open Calculator"` · `"Open code"` · `"Odpri beležnico"` · `"Nickname Visual Studio Code as code"` | Auto-indexes Start Menu, Microsoft Store (`shell:AppsFolder`), and Registry apps with custom aliases |
| **Folders ("Maps") & Files** | `"Make a new folder Project Alpha"` · `"Make a new map Designs"` · `"Nova mapa Slike"` · `"Create a document notes.txt"` | Detects your active **File Explorer** path via Shell COM, creates the folder/file there, and opens it |
| **Google Docs & Workspace** | `"Open Google Docs"` · `"Create a Google Doc"` · `"New Google Sheet"` · `"New Presentation"` | Opens Google Workspace or launches `docs.new` / `sheets.new` / `slides.new` directly |
| **Email Composition** | `"Write an email about project update saying hi team everything is live"` · `"Napiši e-pošto"` | Opens a pre-addressed, pre-filled email draft ready to review and send |
| **Multi-Step Chained Actions** | `"Open Notepad and write grocery list milk coffee fruit"` | Launches the target app, waits for window focus, and dictates your text automatically |
| **UI Numbers & Contextual Click** | `"Show numbers"` → `"3"` · `"Click Save"` · `"Open this"` · `"Click that"` · `"Show grid"` → `"5"` | Scans active window `UIAutomation` controls, glides cursor smoothly, and clicks |
| **Window & Media Control** | `"Snap left"` · `"Snap right"` · `"Maximize"` · `"Show desktop"` · `"Switch window"` · `"Volume up"` · `"Take screenshot"` | Native Win32 window snapping, virtual desktop & media hardware keys, instant PNG screenshots |
| **Standby & Wake Mode** | `"Standby"` / `"Go to sleep"` → `"Wake up"` / `"Hey Pilot open Calculator"` | Ignores all background conversation until woken by voice or `Ctrl+Shift+Space` |

---

## 🏗️ Architecture

```mermaid
flowchart LR
    Mic["winmm.dll 16kHz Mic\n+ Input Device Selector\n+ Pre-Roll VAD"] --> IPC["Headless AI Worker\n(stdin/stdout JSON-RPC)"]
    IPC --> Whisper["Whisper INT8 ONNX\n(Tiny 41MB / Base / Small)\n99-Lang Token Detection"]
    Whisper --> Brain["SmartVoiceBrain\n+ UIAutomation Focus Inspector"]
    Brain -->|Text Input Focused| Type["Win32 SendInput\nUnicode Auto-Dictation"]
    Brain -->|OS / Universal Workflow| Agent["NativeOsController\nApps • Explorer COM • UIAuto • Docs/Email"]
    Agent --> Glow["Click-Through Screen Overlay\nAurora Edge Glow + UI Numbers"]
    Brain --> LangSync["UiLocalizationService\nLive UI Language Morphing"]
    Brain --> TTS["24kHz Kokoro-82M Offline\n+ 25-Lang Neural Human Voices"]
```

---

## 💻 Built for Low-End PCs & Privacy

- **100% Local Speech Recognition**: Powered by quantized INT8 Whisper ONNX models (`whisper-tiny` ~41 MB, `whisper-base` ~77 MB, `whisper-small` ~245 MB) plus a 0-MB-download Windows Offline SAPI option.
- **Eco Mode**: Caps ONNX inference to 2 CPU threads and gates silent microphone frames via pre-roll VAD for near-0% idle CPU usage.
- **Live Windows Personalization Sync**: Automatically blends with your Windows 11 Light/Dark theme and exact wallpaper accent color via DWM Acrylic backdrop APIs.

---

## 🛠️ Build from Source

### Prerequisites
- Windows 10 or Windows 11 (x64)
- [.NET 9.0 Desktop SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [Node.js 20+](https://nodejs.org/)

### Compile & Package Installer
```powershell
# 1. Install local ONNX & Kokoro-82M neural dependencies
npm install

# 2. Build native .NET 9 WPF desktop application
dotnet build desktop/VoxPilot.Desktop.csproj -c Release

# 3. Package standalone single-file VoxPilot-Setup.exe installer
powershell -ExecutionPolicy Bypass -File scripts/pack-payload.ps1
dotnet publish installer/VoxPilot.Installer.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o installer-out
```

---

## ⌨️ Global System-Wide Hotkeys

| Shortcut | Action |
| :--- | :--- |
| **`Ctrl + Shift + Space`** | Toggle **Listening ↔ Standby** (and restore Top Bar from System Tray) |
| **`Alt + Shift + Space`** | Toggle **Dictation-Only ↔ Smart Auto-Context** |
| **`Ctrl + Shift + G`** | Toggle **Clickable UI Numbers Overlay** on active window |

---

## 📄 License

Released under the [MIT License](./LICENSE).
