<div align="center">

<img src="docs/assets/hero.png" alt="VoxPilot, offline voice control for Windows 11: the voice pill after the command Snap left, above the settings window" width="920">

# VoxPilot: offline voice control for Windows

**Control your Windows laptop, open apps, click, and dictate text with your voice, in English and Slovenian.**<br>
Speech recognition runs on your own computer. No account, no subscription, no API key.

[![Download](https://img.shields.io/badge/Download-VoxPilot--Setup.exe-0F6CBD?style=for-the-badge&logo=windows11&logoColor=white)](https://github.com/BMKoscak/VoxPilot/releases/latest/download/VoxPilot-Setup.exe)

[![Latest release](https://img.shields.io/github/v/release/BMKoscak/VoxPilot?label=release&color=0F6CBD)](https://github.com/BMKoscak/VoxPilot/releases/latest)
[![Build](https://github.com/BMKoscak/VoxPilot/actions/workflows/build.yml/badge.svg)](https://github.com/BMKoscak/VoxPilot/actions/workflows/build.yml)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0F6CBD)
[![MIT license](https://img.shields.io/badge/license-MIT-0F6CBD)](LICENSE)

[See it](#see-it) · [What you can say](#what-you-can-say) · [Install](#install) · [Laptops](#made-for-laptops) · [Privacy](#privacy) · [Questions](#questions) · [Slovensko](#slovensko)

</div>

## See it

Say **"Hey Pilot"** or **"Zbudi se"**, then what you want. You can say both in one breath: *"Hey Pilot, open Chrome."*

VoxPilot is a small pill at the edge of the screen. It grows while you speak, shows what it heard and what it did, and shrinks again. It takes no space away from your windows and never takes the focus from the app you are typing in.

| | |
|:--:|:--|
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/pill-sleeping-dark.png"><img src="docs/assets/pill-sleeping-light.png" alt="VoxPilot pill waiting for the wake phrase" width="330"></picture> | **Waiting.** Only a tiny wake phrase detector is running. |
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/pill-listening-dark.png"><img src="docs/assets/pill-listening-light.png" alt="VoxPilot pill with a live waveform while listening" width="330"></picture> | **Listening.** The waveform is your real microphone level. |
| <picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/pill-undo-dark.png"><img src="docs/assets/pill-undo-light.png" alt="VoxPilot pill after the voice command Snap left, with an Undo button" width="330"></picture> | **Done.** Misheard? Press **Undo** or say *"Undo"*. |

<picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/settings-home-dark.png"><img src="docs/assets/settings-home-light.png" alt="VoxPilot home page with the microphone level, power use and recent voice commands" width="100%"></picture>

<details>
<summary><b>More screenshots</b></summary>
<br>

| Click anything by number | Choose the speech model |
|:--:|:--:|
| <img src="docs/assets/overlay-numbers.png" alt="Numbered labels on every button for hands-free clicking in Windows" width="100%"> | <img src="docs/assets/settings-speech-light.png" alt="Speech model choice: Whisper Tiny, Base, Small or Parakeet v3" width="100%"> |
| **All commands, searchable** | **Dark theme, Slovenian** |
| <img src="docs/assets/settings-commands-light.png" alt="List of English and Slovenian voice commands" width="100%"> | <img src="docs/assets/settings-listening-sl-dark.png" alt="Nastavitve poslušanja v slovenščini" width="100%"> |

</details>

## What you can say

Every command works in English and Slovenian. VoxPilot hears which one you speak. The full list is in the app under **What you can say**.

| | English | Slovenian |
|:--|:--|:--|
| **Apps and tabs** | "Open Chrome", "Close tab", "Open a new tab" | "Odpri Chrome", "Zapri zavihek", "Odpri nov zavihek" |
| **Web** | "Search for recipes", "Scroll down", "Click the first link" | "Poišči recepte", "Pomakni dol", "Klikni na prvo povezavo" |
| **Windows** | "Snap left", "Maximize", "Show desktop", "Lock the computer" | "Pripni levo", "Povečaj okno", "Pokaži namizje", "Zakleni računalnik" |
| **Hands-free mouse** | "Show numbers", then "12". "Show grid", "Right click" | "Pokaži številke", nato "12". "Pokaži mrežo", "Desni klik" |
| **Dictation** | Click into any text field and talk. "New line", "Scratch that" | Kliknite v polje in govorite. "Nova vrstica", "Izbriši zadnje" |
| **Files** | "Make a new folder called Designs", "Take a screenshot" | "Ustvari mapo Slike", "Naredi posnetek zaslona" |
| **Sound** | "Volume up", "Mute", "Next song" | "Povečaj glasnost", "Utišaj zvok", "Naslednja pesem" |
| **Ask and remind** | "Set a timer for 5 minutes", "What is 15 percent of 80" | "Nastavi časovnik za 5 minut", "Koliko je ura" |

**Chain commands:** *"Open Notepad and then write meeting notes."*<br>
**Give apps nicknames:** *"Nickname Visual Studio Code as code"*, then *"Open code"*.<br>
**Add your own commands:** a phrase of your choice opens an app, a file or a website, with an answer if you like.

**Prefer keys?** The first shortcut can be changed in Settings.

| Shortcut | What it does |
|:--|:--|
| `Ctrl` + `Shift` + `Space` | Start or stop listening. In push-to-talk mode, hold it while you speak. |
| `Alt` + `Shift` + `Space` | Dictation mode on or off |
| `Ctrl` + `Shift` + `G` | Show numbers on everything you can click |

## Install

1. Download **[VoxPilot-Setup.exe](https://github.com/BMKoscak/VoxPilot/releases/latest/download/VoxPilot-Setup.exe)**.
2. Run it. No administrator rights, no .NET and no Node.js needed: everything is inside, including the speech model.
3. Choose your language and microphone, then say *"Hey Pilot"*.

> [!NOTE]
> The installer is not code-signed yet, so Windows SmartScreen may show "Windows protected your PC". Choose **More info**, then **Run anyway**. To check the download first, compare it with the SHA-256 file on the [release page](https://github.com/BMKoscak/VoxPilot/releases/latest).

**Needs:** Windows 10 (1809 or newer) or Windows 11, 64-bit Intel or AMD, 4 GB of RAM (8 GB is better), about 450 MB of disk space. While it listens it uses 600 MB to 1 GB of memory, and about 300 MB while it waits.<br>
**Updating from version 3?** Run the new installer. Your nicknames, own commands and settings are kept.

## Made for laptops

Version 4 was rebuilt around what goes wrong on laptops.

| Problem | What VoxPilot 4 does |
|:--|:--|
| **Heat and battery** | While it waits, full speech recognition does not run at all. Sound wakes a 3 MB detector that is done in under a tenth of a second. |
| **Different hardware** | Looks at memory, processor, charger and battery saver, and picks threads, animations and voice to match. Changes along when you unplug. |
| **Sleep and docking** | Comes back by itself after sleep, after docking, and when a headset connects or disconnects. |
| **Built-in microphones** | Follows fan noise and adjusts. Can keep Bluetooth headphones in music quality by using the laptop microphone. |
| **Small and high-DPI screens** | Sharp at every scale and on every monitor. Numbers and the mouse grid appear on the screen you are using. |
| **Full-screen videos and games** | The pill hides by itself. |

### Speech models

| Model | Size | Good for |
|:--|--:|:--|
| Whisper Tiny | 41 MB | English on old laptops |
| **Whisper Base** (included) | 77 MB | The default, English and Slovenian |
| Whisper Small | 250 MB | Better accuracy on a faster processor |
| NVIDIA Parakeet v3 | 670 MB | Longer dictation with punctuation in 25 European languages, needs 12 GB of RAM |

### How well does it hear?

Measured with synthetic voices over simulated fan noise, including fast speech and a Slovenian accent in English:

| | Result |
|:--|:--|
| Hears "Hey Pilot" or "Zbudi se" | about 9 times out of 10 |
| Wakes up by mistake | 7 or 8 of 200 ordinary sentences, mostly look-alikes such as "Zgodi se" |
| English commands do the right thing | 92 to 99% in two test rounds |
| Slovenian commands do the right thing | 91 to 95% in two test rounds |
| Time to understand a short command | about 0.7 s on two processor cores |

These are tests, not promises. There is only one free Slovenian test voice, the corrections were tuned with it, and real rooms and microphones differ. You can [repeat the test](#for-developers).

## Privacy

Your voice is turned into text on your computer, and recordings are never stored or sent anywhere. There is no telemetry. VoxPilot only goes online when you use something that needs it:

| When | What is sent |
|:--|:--|
| You ask for the weather | The place name, to [Open-Meteo](https://open-meteo.com) |
| You search the web, open a site, or write an email | The search or address, opened in your own browser |
| You choose another speech model, or a voice speaks for the first time | A download from Hugging Face |
| You turn on **Microsoft online voices** (off by default) | The sentence being spoken, to Microsoft |

## Questions

<details>
<summary><b>How is it different from Windows Voice Access?</b></summary>

Voice Access is built into Windows 11 and is excellent for full hands-free control in the languages it supports. VoxPilot also runs on Windows 10, understands Slovenian, switches between two languages by itself, wakes with a phrase, and lets you add nicknames and macros. You can use both.
</details>

<details>
<summary><b>Does it work without internet?</b></summary>

Yes. Commands, dictation and the wake phrase work offline right after installation. The natural English voice is downloaded the first time it speaks.
</details>

<details>
<summary><b>It does not hear me. What can I do?</b></summary>

Open VoxPilot and look at the level on the Home page while you talk. If it does not move, choose another microphone under **Listening**, and check that Windows **Settings > Privacy & security > Microphone** allows desktop apps. If it moves but stays low, raise the sensitivity there.
</details>

<details>
<summary><b>Can I use my own wake phrase?</b></summary>

Yes, under **Listening**. "Hey Pilot", "Zbudi se" and "Wake up" have a trained detector. Other phrases are checked with Whisper Tiny, which is downloaded once, uses more power and is less certain.
</details>

<details>
<summary><b>Which languages does it understand?</b></summary>

Commands are in English and Slovenian. Dictation works in every language the chosen model knows. Pick yours under **Speech**.
</details>

<details>
<summary><b>Can it control programs that run as administrator?</b></summary>

No. Windows does not let normal programs click or type there. VoxPilot tells you when that is the reason.
</details>

## Slovensko

**VoxPilot je brezplačen program za glasovno upravljanje računalnika z Windows, ki razume slovensko.** Recite *"Zbudi se"* in nato na primer *"odpri Chrome"*, *"zapri zavihek"*, *"povečaj glasnost"* ali *"nastavi časovnik za 5 minut"*. Besedilo lahko narekujete v katerikoli program. Prepoznavanje govora teče na vašem računalniku, brez računa in naročnine. Tudi vmesnik je v slovenščini.

[Prenesite VoxPilot za Windows](https://github.com/BMKoscak/VoxPilot/releases/latest/download/VoxPilot-Setup.exe)

## For developers

```mermaid
flowchart LR
    Mic["Microphone"] --> Seg["Phrase detection<br>follows room noise"]
    Seg -->|asleep| Wake["Wake phrase detector<br>~3 MB"]
    Seg -->|awake| Asr["Whisper or Parakeet"]
    Wake -->|heard| Asr
    Asr --> Brain["Command or dictation?"]
    Brain --> Win["Windows: apps, UI Automation,<br>keyboard, mouse"]
    Brain --> Voice["Spoken reply<br>Kokoro or Windows voice"]
```

The app is C# and WPF on .NET 10 (`desktop/`). Speech models run in a hidden Node.js process (`src/`) that talks to the app over standard input and output. No network port is opened.

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and [Node.js 22](https://nodejs.org). [Inno Setup 6](https://jrsoftware.org/isinfo.php) is only needed for the installer.

```powershell
git clone https://github.com/BMKoscak/VoxPilot.git
cd VoxPilot
npm ci
dotnet run --project desktop                 # start the app

npm test                                     # speech worker tests
dotnet run --project tests/VoxPilot.Tests    # command and app logic tests
node scripts/eval-voice.js                   # measure the wake phrase
node scripts/eval-voice.js --clips data/eval/commands
dotnet run --project tests/VoxPilot.Tests -- --voice data/eval/commands   # measure spoken commands
scripts\build-release.ps1                    # build dist\VoxPilot-Setup.exe
```

Every push is built on Windows. The build renders every window, installs VoxPilot without .NET or Node.js present, runs a self-test with real speech, and tries an update from version 3. The screenshots above come from that build. [Bug reports and pull requests](https://github.com/BMKoscak/VoxPilot/issues) are welcome.

## Credits

[Whisper](https://github.com/openai/whisper) by OpenAI, [Parakeet TDT v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) by NVIDIA, [Kokoro](https://huggingface.co/hexgrad/Kokoro-82M) by hexgrad, [speech embedding](https://tfhub.dev/google/speech_embedding/1) by Google as converted by [openWakeWord](https://github.com/dscripka/openWakeWord), [Transformers.js](https://github.com/huggingface/transformers.js) and [ONNX Runtime](https://onnxruntime.ai). Licences are in [THIRD-PARTY.md](THIRD-PARTY.md).

VoxPilot is released under the [MIT License](LICENSE).
