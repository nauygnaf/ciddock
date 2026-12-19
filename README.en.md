<div align="center">

# CidDock

**A fast, secure IPFS gateway downloader for Windows — your gateway token never leaks**

Windows desktop downloader + Chrome / Edge one-click capture extension

[![Release](https://img.shields.io/github/v/release/nauygnaf/ciddock?style=flat-square&color=002FA7)](https://github.com/nauygnaf/ciddock/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/nauygnaf/ciddock/ci.yml?style=flat-square&label=CI)](https://github.com/nauygnaf/ciddock/actions/workflows/ci.yml)
[![Platform](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D4?style=flat-square)](https://github.com/nauygnaf/ciddock/releases)
[![Browser](https://img.shields.io/badge/Extension-Chrome%20%7C%20Edge%20(MV3)-10B981?style=flat-square)](https://github.com/nauygnaf/ciddock/releases)
[![License](https://img.shields.io/badge/License-MIT-64748B?style=flat-square)](LICENSE)

[简体中文](README.md) | English

</div>

---

## What is it?

Many resources are shared as a bare IPFS **CID** (`Qm...` / `bafy...`). Public gateways are often slow or fail on large files, and putting a private gateway token (e.g. Pinata) in the URL leaks it into browser history and logs.

**CidDock** lets you paste CIDs and download them through *your own* gateway with **multi-connection segmented downloads, resume support and full-folder downloads**, authenticating via HTTP headers so the token **never appears in URLs or download history**.

<p align="center">
  <img src="docs/images/desktop-preview-en.png" width="68%" alt="CidDock Desktop: Multi-connection download queue and live throughput sparkline" />
  &nbsp;
  <img src="docs/images/extension-popup-en.png" width="27%" alt="CidDock Extension: One-click page CID capture" />
</p>

## Features

- **8-way segmented downloads + resume** — survives network drops and app restarts (`.part` + `.part.json`).
- **UnixFS directory download** — recursively expands folder CIDs and preserves the directory tree.
- **Browser extension** — click the toolbar icon to extract every CID on the current page, then batch-download.
- **Header-based auth** — `x-pinata-gateway-token`, `Authorization: Bearer` or a custom header.
- **Magic-byte sniffing** — restores missing extensions (`.mp4`, `.pdf`, `.zip`, `.png`, …).
- **Global rate limit, pause / resume, IPNS resolution, sanitized diagnostics export.**

## Install

From [Releases](https://github.com/nauygnaf/ciddock/releases/latest):

| File | Description |
|---|---|
| `CidDock-Setup-x.x.x-win-x64.exe` | Installer (recommended), self-contained runtime |
| `CidDock.exe` | Portable single-file executable |
| `CidDock-Extension.zip` | Browser extension — unzip, open `chrome://extensions` / `edge://extensions`, enable *Developer mode*, *Load unpacked* |
| `SHA256SUMS.txt` | Checksums |

Requires Windows 10 1809+ / Windows 11 (x64) and the WebView2 Runtime (preinstalled on Windows 11).

## Quick start

1. Open **Gateway & Security**, enter your gateway URL (e.g. `https://xxx.mypinata.cloud`) and token, click **Test**, then **Save (encrypted)**. Tokens are protected with Windows DPAPI (CurrentUser).
2. Go to **Download Queue** and paste one or more lines in any of these forms:

```text
QmXoypizjW3WknFiJnKLwHCnL72vedxjQkDDP1mXWo6uco
ipfs://bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi/video.mp4
https://ipfs.io/ipfs/bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi
/ipns/k51qzi5uqu5...
```

3. Click **Start** — progress, speed and ETA are shown live.

## Security

Token-at-rest encryption (DPAPI on desktop; optional PBKDF2-600k + AES-256-GCM master password in the extension), cross-origin redirect blocking, path-traversal checks, and end-to-end log scrubbing. See [SECURITY.md](SECURITY.md) (Chinese) for the full STRIDE threat model. Report vulnerabilities via [private advisory](https://github.com/nauygnaf/ciddock/security/advisories/new).

## Build from source

```powershell
dotnet build CidDock.sln -c Release -warnaserror
dotnet test CidDock.sln -c Release --no-build
cd extension; npm ci; npm test
# Release build (self-contained exe + installer + checksums)
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1
```

Requires .NET 8 SDK and Node.js 20+.

## License

[MIT](LICENSE)
