<p align="center">
  <img src="Assets/wSpot-logo.png" alt="wSpot Logo" width="112" />
</p>

<h1 align="center">wSpot — Spotlight Launcher for Windows</h1>

<p align="center">
  A fast, keyboard-first desktop launcher for Windows built with WPF and .NET 8.<br/>
  Search apps, full-drive files, Windows settings, open windows, clipboard history, inline terminal commands, calculations, and streaming AI — all from one hotkey.
</p>

<p align="center">
  <a href="https://github.com/VanshGupta150/wSpot/actions/workflows/ci.yml"><img src="https://github.com/VanshGupta150/wSpot/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078d4.svg" alt="Platform" />
  <img src="https://img.shields.io/badge/.NET-8.0-512BD4.svg" alt=".NET 8" />
  <img src="https://img.shields.io/badge/tests-188%20passed-2ea44f.svg" alt="Tests" />
  <a href="https://github.com/VanshGupta150/wSpot/releases"><img src="https://img.shields.io/badge/release-v1.0.0-blue.svg" alt="Release" /></a>
</p>

---

## Features

### Instant Search & Smart Ranking
- **Global Hotkey & System Tray:** Press `Ctrl + Space` anywhere to toggle wSpot (automatically falls back to `Alt + Space`, `Ctrl + Shift + Space`, etc. if occupied). Right-click the tray icon for **Open wSpot**, **Settings...**, **AI Chat...**, **Terminal...**, or **Exit**.
- **Single-Instance Guard:** Launching `wSpot.exe` again wakes the running instance instead of spawning duplicates.
- **Live Start Menu Watcher:** Newly installed or removed `.lnk` apps refresh automatically in the background without restarting wSpot.
- **Fuzzy Matching + Frecency:** Subsequence matching with match highlighting, famous abbreviations (`gc`, `np`, `ps`, `vs`, `cmd`, `wt`, `osk`), and exponential-decay frecency ranking (14-day half-life).
- **Direct Path Opening:** Paste any folder, file, or executable path (including quoted paths, `~`, `%APPDATA%`, or `\\server\share`) to open it directly at rank #1.

### 3-Tier File & Folder Search
wSpot works out of the box on any Windows 10/11 PC and automatically picks the fastest available engine:
1. **Tier 1 — Everything IPC (`WM_COPYDATA`)** *(fastest, optional)*: Direct in-memory IPC queries against [voidtools Everything](https://www.voidtools.com/) across all NTFS drives. Falls back to `es.exe` if needed.
2. **Tier 2 — Windows Search Index (`SYSTEMINDEX`)**: Built-in Windows Search via `ADODB` COM (`SCOPE='file:'`), using fast word-prefix `CONTAINS` with an automatic `LIKE` fallback for mid-word matches and extensions. Also merges custom **extra folders** configured in Settings.
3. **Tier 3 — Built-in Folder Scan**: Scans Desktop, Downloads, Documents, Pictures, Videos, Music, plus any custom folders you add (capped and noise-filtered in memory).

If Everything isn't detected on first launch, wSpot shows a one-time optional setup prompt (**Install Everything** via `winget`, **Maybe Later** with a 7-day snooze, or **Don't ask again**).

### Windows Settings & Direct Toggles
- Search **39 built-in Windows Settings pages** (`ms-settings:`) plus **4 live system toggles**: **Mute / Unmute**, **Dark / Light Mode**, **Bluetooth On/Off** (with connected device status), and **Wi-Fi On/Off**.
- Dedicated **Setting** badge with gear icon.

### Rich Calculator & Quick Tools
Works both in normal search and in calculator-only mode (`=`):
- **Math expressions:** `2+3*4`, `sqrt(144) + 5`, `2^10`, `sin(pi/2)`, `log2(64)`
- **Unit conversions:** `10 km to miles`, `100 c to f`, `32 f in c`, `5 kg to lbs`, `2 gb to mb`, `90 min to hr`, `100 mph to kmh`, `1 gal to l`
- **Base conversions & literals:** `255 to hex`, `10 to bin`, `255 to oct`, `0xFF`, `0b1010`, `0xFF to bin`
- **Unix timestamps:** `ts`, `timestamp 1700000000`, `ts 1700000000000`
- **Color preview:** `#FF5733` or `#F53` renders a live color swatch with RGB & HSL (press `Enter` to copy RGB)

### Productivity Tools
- **Window Switcher (`w `):** Lists visible top-level windows (skips hidden, tool, and cloaked windows). `Enter` restores and focuses the selected window.
- **Clipboard History (`cb` / `clip `):** Rolling in-memory history of the last 50 unique text clips (with filter and **Clear clipboard history** row). Skips sensitive password-manager clips (`ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory = 0`) and is **never written to disk.**
- **Persistent Inline Terminal (`>`):**
  - Runs PowerShell or CMD commands **directly inside the main wSpot window** below the search bar (click the `PS` / `CMD` pill to toggle). Keeps `cd` directory state, environment variables, command history (`↑`/`↓`), and live output — stripped of ANSI color codes and capped at the last 5,000 lines with smart auto-scroll.
  - **Zero-flash openers:** Unchained opener commands (`start`, `explorer`, `code`, `notepad`, `calc`, `mspaint`, `wt`) close wSpot automatically once launched; `code` runs inside the hidden shell to avoid flashing `code.cmd`. Silent non-opener commands (`mkdir`, `git add`, `set`, `cd`) stay open and display `Done`.
  - **Interactive routing:** Commands needing a real console (`ssh`, `vim`, `nano`, bare `python`/`py`/`node`/`cmd`/`powershell`/`pwsh`/`wsl`, `npm init`, `diskpart`, `git rebase -i`, `git commit` without `-m`) open straight in a real terminal with a short note in the panel.
  - **Process control:** `Ctrl+C` kills only processes started by the command running now (leaving earlier apps like `start charmap` open and keeping the shell alive; falls back to restarting only the shell itself if no new child exists).
  - **Hand off anytime (`Ctrl+Enter`):** Opens Windows Terminal (`wt.exe`, if installed) or PowerShell/CMD at the current folder, prints the session transcript from a temp file (deleted right after printing), appends earlier commands to PowerShell `PSReadLine` history *(CMD has no persistent history file)*, and runs anything currently typed in the box.
- **Inline Streaming AI Assistant (`? ` / `ai `):**
  - Answers stream **directly inside the main wSpot window** with follow-ups typed right in the same search box (click the `Auto` / `Gemini` / `Ollama` pill to switch; no web-search row clutter).
  - Supports **Local Ollama** (`http://127.0.0.1:11434`) and **Google Gemini** (`Auto`, `Gemini`, or `Ollama`), labels every reply with the **actual model that answered** (or `wSpot Indexer` for instant local PC lookups), renders Markdown with copyable code blocks, and attaches clickable **Open / Reveal** cards for local file queries.
  - `Ctrl+Enter` opens the topic in your browser; `Ctrl+N` starts a new chat.
- **Clean Reopen & Pinning (`Ctrl+P`):**
  - `Esc` or clicking outside hides wSpot **without killing running commands or losing Terminal / AI history**; reopening shows the clean search bar, and typing `>` or `?` restores your preserved session.
  - Press `Ctrl+P` to toggle pinning per mode — inline Terminal (`>`) and AI (`?`) are pinned by default (stay open behind other apps, visible in taskbar & Alt+Tab, and `Ctrl+Space` brings them to front or hides them when focused). Normal Launcher stays always-on-top and hides on click-outside unless pinned.

---

## Customization

Open **wSpot Settings** via **System Tray → Settings...** or by typing `wSpot Settings` in the launcher. Every visual change **previews live** across all open windows, saves on **Save Changes**, and reverts on **Cancel / Esc**.

| Setting | Default | Options |
|---|---|---|
| **Color Theme** | **Classic Dark** | `Classic Dark`, `wSpot Prism`, `Midnight Glass`, `Nord Frost`, `Emerald Forest`, `Soft Mist` *(warm low-glare light)* |
| **Window Opacity** | `90%` | `50%` – `100%` |
| **Card Opacity** | `100%` | `60%` – `100%` |
| **Launcher Width** | `1000 px` | `760` – `1160 px` |
| **Global Hotkey** | `Ctrl + Space` | `Ctrl+Space`, `Alt+Space`, `Ctrl+Shift+Space`, `Alt+Shift+Space`, `Ctrl+Alt+Space` |
| **Start with Windows** | **On** *(first run)* | Creates/removes `wSpot.lnk` in `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup` |
| **Extra Search Folders** | None | Custom folders scanned when Everything isn't running |
| **Excluded Folders** | None | Hidden from all file search results |
| **AI Provider / Models / Key / Timeout** | `Auto` / `180 s` | Timeout configurable `15` – `300 s` |

---

## Quick-Mode Prefixes & Shortcuts

| Input / Key | Action |
|---|---|
| `Ctrl + Space` | Toggle wSpot (configurable in Settings) |
| `f <query>` | Files & folders only |
| `a <query>` | Apps only |
| `s [query]` | Windows Settings & direct toggles |
| `w [query]` | Open window switcher |
| `cb [query]` / `clip [query]` | In-memory clipboard history |
| `= <expr>` | Calculator, unit/base conversions, timestamps, color swatches |
| `> [command]` | Inline Terminal right below the search bar (`PS`/`CMD` pill, `↑↓` history) |
| `? <prompt>` / `ai <prompt>` | Inline AI Assistant (`Auto`/`Gemini`/`Ollama` pill; follow-ups in the same box) |
| `C:\path\to\item` / `%APPDATA%` / `~` | Open folder, file, or executable directly |
| `Enter` | Launch, switch, toggle, run command, ask AI, or copy result |
| `Ctrl + Enter` | Reveal in Explorer · open real terminal (`>`) · search web (`?`) |
| `Ctrl + C` | Stop the running child program in `>` mode (keeps shell alive) |
| `Ctrl + N` | Start a new AI chat in `?` mode |
| `Ctrl + P` | Pin / unpin wSpot (behind other apps, taskbar & Alt+Tab) |
| `Esc` | Hide wSpot (shows clean bar on reopen; keeps active sessions alive) |

---

## Prerequisites

**To run the standalone portable `.exe`:**
- **Required:** Windows 10 or Windows 11 (64-bit)
- **Optional (recommended):** [voidtools Everything](https://www.voidtools.com/) for instant full-drive file indexing
- **Optional (local AI):** [Ollama](https://ollama.ai/) running locally (e.g. `ollama pull qwen2.5:7b`)
- **Optional (cloud AI):** Google Gemini API key (configured inside **Settings → AI Assistant** or via `GEMINI_API_KEY`)

**To build from source:**
- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows 10/11 (targets `net8.0-windows10.0.19041.0`)

---

## Installation, Build & Publish

### Portable Standalone Executable
1. Download the latest release archive from [Releases](https://github.com/VanshGupta150/wSpot/releases), extract it, and run `wSpot.exe`.
2. wSpot adds itself to your Windows Startup folder once on first launch (can be turned off anytime in **Settings**).

### Build & Run From Source
```powershell
git clone https://github.com/VanshGupta150/wSpot.git
cd wSpot

dotnet build wSpot.slnx -c Release
dotnet run --project wSpot.csproj -c Release
```

### Publish Commands
```powershell
# Framework-dependent publish (requires .NET 8 Desktop Runtime)
dotnet publish wSpot.csproj -c Release -o bin\Release\net8.0-windows\publish

# Self-contained single-file Windows x64 executable
dotnet publish wSpot.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish\wSpot-win-x64
```

---

## Project Structure

```text
wSpot/
├── Assets/                  # Multi-size wSpot.ico and wSpot-logo.png
├── Styles/
│   └── Theme.xaml           # Shared dynamic resource dictionary & controls
├── Models/                  # AppEntry, UsageRecord
├── Helpers/                 # HighlightText, MarkdownViewer, RelayCommand
├── ViewModels/              # MainViewModel, AiChatViewModel, TerminalViewModel, ResultItem
├── Views/                   # MainWindow, SettingsWindow, EverythingSetupWindow
├── Services/
│   ├── AI/                  # AiService (Ollama/Gemini streaming + fallback)
│   ├── Config/              # AppDatabase, AppSettingsService (+ HotkeyConfig), ThemeService
│   ├── Ranking/             # FuzzyMatcher, ResultRanker, FrecencyScorer, QueryMode
│   ├── Search/              # Everything IPC/CLI, WindowsSearchClient, FolderScan, FileSearchService, Filters
│   ├── Shell/               # TerminalService, ShellCommandHelper
│   ├── System/              # AppIndexer, AppWatcher, TrayIcon, StartupShortcut, SettingsCatalog, SystemToggles, WindowSwitcher, ClipboardHistory, IconProvider, ProcessLauncher, QuickCommandCatalog
│   └── Tools/               # ExpressionEvaluator, QuickTools, WebSearch
├── tests/wSpot.Tests/       # Feature-grouped xUnit test suite
├── docs/                    # Project reports, UML diagrams, and screenshots
├── App.xaml(.cs)            # Single-instance mutex & activation handler
└── wSpot.csproj / wSpot.slnx
```

---

## Privacy & Local Data

- **Local SQLite database:** `%LocalAppData%\wSpot\wspot.db` (app index, frecency stats, settings, saved theme, optional Gemini API key encrypted with Windows DPAPI).
- **Search latency log:** `%LocalAppData%\wSpot\search-log.csv` (query length, timings, active engine, result count — never stores query text or file paths).
- **Clipboard history:** Stored **strictly in RAM** (max 50 clips) and cleared when wSpot exits.
- **No telemetry** or external analytics.

---

## Testing & CI

```powershell
dotnet test wSpot.slnx
```

All unit tests run cleanly without requiring Everything, Ollama, or a Gemini API key (CI runs on `windows-latest` via [ci.yml](.github/workflows/ci.yml)).

---

## License

Developed as a Semester 5 Software Engineering Project.
