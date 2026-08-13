<div align="center">
  <img src="assets/hero.svg" alt="DSH-Web Desktop hero" width="100%" />

  <p><strong>One double-click from DeepSeek Harness source to a native Windows workspace.</strong></p>
  <p><strong>双击即用：把 DeepSeek Harness Web UI 装进原生 Windows 窗口。</strong></p>

  <p>
    <a href="README.md">English</a> · <a href="README.zh-CN.md">简体中文</a>
  </p>

  <p>
    <a href="https://github.com/ding7015869-alt/dsh-web-desktop/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/ding7015869-alt/dsh-web-desktop?style=flat-square&color=2563eb"></a>
    <a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-MIT-22c55e?style=flat-square"></a>
    <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4?style=flat-square&logo=windows11">
    <img alt="Architecture" src="https://img.shields.io/badge/arch-x64-64748b?style=flat-square">
    <a href="https://github.com/ding7015869-alt/dsh-web-desktop/actions"><img alt="Build" src="https://img.shields.io/github/actions/workflow/status/ding7015869-alt/dsh-web-desktop/build.yml?branch=main&style=flat-square&label=build"></a>
  </p>

  <p>
    <a href="https://github.com/ding7015869-alt/dsh-web-desktop/releases/latest/download/DSH-Web.exe"><strong>Download DSH-Web.exe</strong></a>
    ·
    <a href="#quick-start"><strong>Quick Start</strong></a>
    ·
    <a href="#中文速览"><strong>中文速览</strong></a>
  </p>
</div>

> [!IMPORTANT]
> DSH-Web Desktop is an independent community wrapper, not an official DeepSeek product. DeepSeek Harness is currently a developer preview and may introduce breaking changes.

## Why DSH-Web Desktop?

DeepSeek Harness already ships a capable browser UI. On Windows, however, using a source checkout normally means opening a terminal, starting `dsh web`, keeping that console alive, and managing the background process yourself. DSH-Web Desktop turns that routine into a native desktop experience:

- **Double-click launch** — starts the local gateway silently and opens the UI in one window.
- **No-Git first run** — downloads the official DeepSeek Harness ZIP with progress, extracts it, and installs dependencies automatically.
- **Recovery built in** — falls back to Git when available, guides Node.js installation, and supports retrying without restarting the app.
- **Native WebView2 shell** — keeps the complete Web UI, links, downloads, settings, and plugins.
- **Tray resident** — closing or minimizing hides the app while the local service continues running.
- **Clean shutdown** — a Windows Job Object terminates the child service when the app exits.
- **Port-aware** — reuses an existing service on the selected port instead of spawning a duplicate.
- **Local by design** — the wrapper itself has no telemetry or data-upload code.

## Interface

<img src="assets/product-showcase-v2.png" alt="DSH-Web Desktop product showcase" width="100%" />

<sub>Presentation artwork built from authentic Windows captures. Private session titles in the secondary panel were replaced with neutral placeholders.</sub>

### Authentic Windows capture

<img src="assets/windows-compact.png" alt="DSH-Web Desktop running on Windows with the sidebar collapsed" width="100%" />

<table>
  <tr>
    <td width="62%"><img src="assets/tray-notification.png" alt="DSH-Web system tray notification" /></td>
    <td width="38%" align="center"><img src="assets/desktop-icon.png" alt="DSH-Web desktop icon" width="124" /></td>
  </tr>
  <tr>
    <td align="center"><strong>Tray resident / 托盘驻留</strong></td>
    <td align="center"><strong>Desktop icon / 桌面图标</strong></td>
  </tr>
</table>

<sub>Captured from the supplied v1.3.x Windows build. The exact embedded Web UI may change as the upstream developer preview evolves.</sub>

<details>
<summary><strong>Startup experience</strong></summary>

<br />
<img src="assets/startup-preview.svg" alt="DSH-Web Desktop startup screen" width="100%" />

The animated whale and progress text are rendered while the local gateway starts. First launch may take 20–60 seconds depending on the machine and dependency state.
</details>

## Quick Start

### Requirements

| Requirement | Details |
|---|---|
| OS | Windows 10/11 x64 |
| WebView2 | Included with Windows 11; available from Microsoft for Windows 10 |
| Node.js | 18+ on `PATH`, or set `nodeExe` in the config |
| DeepSeek Harness | Optional before launch; v1.3.2 can download and install the official source automatically |

### Fastest path

1. Download [`DSH-Web.exe`](https://github.com/ding7015869-alt/dsh-web-desktop/releases/latest/download/DSH-Web.exe).
2. Double-click it — an existing DeepSeek Harness installation is optional.
3. If Harness is not installed, choose **Yes** and select a folder. The client downloads and installs it for you.

<img src="assets/automatic-install.png" alt="DSH-Web Desktop automatically downloading DeepSeek Harness on first run" width="100%" />

<sub>Authentic v1.3.2 first-run capture: DeepSeek Harness was not installed before launch; the client is downloading the official source archive automatically.</sub>

If no valid checkout is found, the first-run guide offers three paths:

1. **Yes — install automatically:** checks Node.js, asks for an install folder, downloads the official upstream ZIP with visible progress, extracts it, and installs dependencies. Git is not required. If the download fails and Git is available, the app automatically falls back to a shallow clone.
2. **No — I already installed it:** scans fixed drives for compatible source checkouts and lets you choose one.
3. **Cancel:** exits without changing anything.

### Install DeepSeek Harness manually

Follow the current upstream source instructions:

```powershell
git clone https://github.com/deepseek-ai/deepseek-harness.git
cd deepseek-harness
pnpm install
pnpm run build
```

Then copy `DSH-Web.exe` into that folder and launch it. See the [official DeepSeek Harness repository](https://github.com/deepseek-ai/deepseek-harness) for the latest compatibility notes.

## Configuration

Copy `dsh-web.config.json.example` to `dsh-web.config.json` beside the EXE:

```json
{
  "port": 3080,
  "workDir": "D:\\DeepSeek-Harness",
  "nodeExe": "C:\\Program Files\\nodejs\\node.exe"
}
```

| Field | Purpose | Default |
|---|---|---|
| `port` | Local Web UI port; `--port` takes precedence | `3080` |
| `workDir` | DeepSeek Harness source root | EXE directory |
| `nodeExe` | Absolute path to `node.exe` | First `node.exe` on `PATH` |

Command-line example:

```powershell
./DSH-Web.exe --port 3090
```

## How It Works

```mermaid
flowchart LR
    A["Double-click DSH-Web.exe"] --> B{"Port already active?"}
    B -- Yes --> E["Connect to existing local UI"]
    B -- No --> C["Start dsh web silently"]
    C --> D["Wait for 127.0.0.1:port"]
    D --> E
    E --> F["Render in WebView2"]
    F --> G["Tray resident / browser fallback"]
    G --> H["Clean child-process shutdown"]
```

The wrapper launches Node with the DeepSeek Harness TypeScript entrypoint, listens only on the configured local port, and renders `http://127.0.0.1:<port>` inside Microsoft WebView2.

## Build from Source

Install [.NET SDK 9.0](https://dotnet.microsoft.com/download/dotnet/9.0), then:

```powershell
cd src
dotnet restore
dotnet publish DSHWebApp.csproj -c Release -o ./out
```

The project publishes a self-contained Windows x64 single-file executable. GitHub Actions also builds the project on every push and pull request.

## Privacy, Security & Verification

- The wrapper contains no telemetry or analytics code.
- All service traffic opened by the wrapper targets `127.0.0.1`.
- Logs are written beside the executable as `dsh-web.out.log`, `dsh-web.err.log`, and `dsh-web.crash.log`.
- The app downloads the official upstream source archive and installs npm dependencies only after the user chooses automatic installation. A Git clone is used only as a download fallback when Git is already available.
- Verify release downloads against `SHA256SUMS.txt` attached to each release.
- Review [SECURITY.md](SECURITY.md) before reporting a vulnerability.

## 中文速览

DSH-Web Desktop 是一个面向 Windows 10/11 x64 的 DeepSeek Harness 桌面壳：双击 EXE 后，它会在后台静默启动本地 `dsh web` 服务，并通过 WebView2 在原生窗口中显示完整界面。

你会得到：

- 无需手动开终端；
- 首次运行直接下载官方 Harness 压缩包，无需预装 Git；
- 下载进度、自动解压、依赖安装、失败回退与重试一条龙；
- 原生窗口、启动动画与系统托盘；
- 端口复用、日志记录和干净退出；
- 包装器本身无遥测、无数据上传代码。

完整中文文档、安装步骤、配置说明和常见问题请阅读 [`README.zh-CN.md`](README.zh-CN.md)。

## FAQ

<details>
<summary><strong>“DeepSeek Harness source entry was not found”</strong></summary>

Place the EXE in the upstream repository root, use the first-run guide, or set `workDir` in `dsh-web.config.json`.
</details>

<details>
<summary><strong>“Node.js was not found”</strong></summary>

Install Node.js 18+ and add it to `PATH`, or set the absolute `nodeExe` path in the config.
</details>

<details>
<summary><strong>Where did the window go after I minimized it?</strong></summary>

It is in the Windows system tray. Double-click the whale icon to restore the window, or right-click it for **Show window**, **Open in browser**, and **Exit**.
</details>

<details>
<summary><strong>Why is a used port not an error?</strong></summary>

If the configured port is already listening, DSH-Web assumes a compatible local service is active and connects to it instead of launching another process.
</details>

## Credits & License

- DeepSeek Harness is developed by [DeepSeek AI](https://github.com/deepseek-ai/deepseek-harness) and licensed separately under MIT.
- `app.ico` originates from the DeepSeek Harness repository; copyright remains with its original authors.
- This community wrapper is released under the [MIT License](LICENSE).

<div align="center">
  <p>If this wrapper saves you a terminal window, please consider giving the repository a ⭐.</p>
  <p>如果这个客户端让你的 DeepSeek Harness 更顺手，欢迎点一个 ⭐ 支持持续更新。</p>
</div>
