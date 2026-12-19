# CidDock

Windows IPFS gateway downloader (.NET 8 + WebView2) with a Chrome / Edge (MV3) browser extension.

[![Release](https://img.shields.io/github/v/release/nauygnaf/ciddock?style=flat-square)](https://github.com/nauygnaf/ciddock/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/nauygnaf/ciddock/ci.yml?style=flat-square&label=CI)](https://github.com/nauygnaf/ciddock/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/nauygnaf/ciddock?style=flat-square)](LICENSE)

[简体中文](README.md) | English

---

### Background

When you only have bare IPFS CIDs (`Qm...` / `bafy...`) or directory CIDs, running a full local Kubo daemon is often unnecessary, while plain browser downloads fail to resume large files or fetch directories. Passing private gateway tokens (e.g., Pinata) as URL query parameters also leaves credentials in browser history and logs.

CidDock downloads files and directories through public or private IPFS gateways with segmented resume support and header-based authentication.

<p align="center">
  <img src="docs/images/desktop-preview-en.png" width="68%" alt="CidDock Desktop" />
  &nbsp;
  <img src="docs/images/extension-popup-en.png" width="27%" alt="CidDock Extension" />
</p>

## Features

- **Gateways**: includes built-in public gateways (`ipfs.io`, `dweb.link`, `w3s.link`, `4everland.io`) with parallel latency testing, and supports private gateways such as Pinata, Filebase, or self-hosted Kubo.
- **Segmented downloads & resume**: up to 8 HTTP Range connections per file (capped at 2 by default on public gateways to reduce HTTP 429s), `.part` resume checkpoints with periodic disk flushing, adaptive 429 concurrency backoff, global rate limiting, and system tray mode.
- **Directories & paths**: recursive UnixFS directory downloads preserving folder structure, multi-line batch input, `/ipns/` resolution, and magic-byte extension detection for unnamed files.
- **Auth & credential handling**: sends tokens via HTTP headers instead of URL query strings, blocks cross-origin redirects in private gateway mode, and scrubs tokens from logs and diagnostics. Desktop stores tokens with Windows DPAPI (CurrentUser); the extension uses browser storage isolation by default with an optional passphrase vault (PBKDF2-SHA256 600,000 iterations + AES-256-GCM). See [SECURITY.md](SECURITY.md) for the threat model and boundaries.
- **Browser extension (MV3)**: no persistent content scripts; scans the active tab for CIDs and filenames on click, then downloads directly or copies targets to the desktop app.
- **UI**: English / Chinese toggle and 4 themes.

### Current limitations

- CidDock is currently a gateway client, not a full trustless P2P node. Streaming SHA-256 verification before commit is implemented for single-block CIDv1 `raw` (`0x55`) files; full IPIP-402 CARv1 DAG verification and local IPNS signature verification are tracked in [docs/RFC-TRUSTLESS-V1.md](docs/RFC-TRUSTLESS-V1.md).
- Release binaries are currently unsigned (no commercial Authenticode certificate), so Windows SmartScreen may warn on first launch.

## Install

Download from [Releases](https://github.com/nauygnaf/ciddock/releases/latest) (Windows 10 1809+ / Windows 11 x64):

| File | Description |
|---|---|
| `CidDock-Setup-x.x.x-win-x64-fd.exe` | Lightweight installer (~6 MB, requires .NET 8 Desktop Runtime; wizard prompts if missing) |
| `CidDock-Setup-x.x.x-win-x64.exe` | Self-contained installer (~69 MB, runtime bundled) |
| `CidDock.exe` | Portable single-file executable (~75 MB) |
| `CidDock-Extension.zip` | Browser extension — unzip, open `chrome://extensions` or `edge://extensions`, enable *Developer mode*, and *Load unpacked* |
| `SHA256SUMS.txt` | SHA-256 checksums |

> Requires WebView2 Runtime (preinstalled on Windows 11). If SmartScreen prompts on an unsigned binary, verify `SHA256SUMS.txt` first or build from source.

## Usage

1. Built-in public gateways work on first launch. Open **Download Queue** and paste one or more lines:

```text
QmXoypizjW3WknFiJnKLwHCnL72vedxjQkDDP1mXWo6uco
ipfs://bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi/video.mp4
https://ipfs.io/ipfs/bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi
/ipns/k51qzi5uqu5...
```

2. To use a private gateway, configure the gateway URL and token in **Gateway & Security**, test connectivity, and save.

## Build from source

Requires Windows 10/11 (x64), [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), and Node.js 20+ (extension tests).

```powershell
dotnet build CidDock.sln -c Release -warnaserror
dotnet test CidDock.sln -c Release --no-build
cd extension; npm ci; npm test

# Release build (self-contained by default; pass -FrameworkDependent for the lightweight build)
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1
```

## License

[MIT](LICENSE). Report security issues via [GitHub Private Vulnerability Reporting](https://github.com/nauygnaf/ciddock/security/advisories/new).
