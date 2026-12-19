# CidDock

Windows 下的 IPFS 网关下载客户端（.NET 8 + WebView2），附带一个 Chrome / Edge（MV3）浏览器扩展。

[![Release](https://img.shields.io/github/v/release/nauygnaf/ciddock?style=flat-square)](https://github.com/nauygnaf/ciddock/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/nauygnaf/ciddock/ci.yml?style=flat-square&label=CI)](https://github.com/nauygnaf/ciddock/actions/workflows/ci.yml)
[![License](https://img.shields.io/github/license/nauygnaf/ciddock?style=flat-square)](LICENSE)

简体中文 | [English](README.en.md)

---

### 背景

手头只有 IPFS CID（`Qm...` / `bafy...`）或目录 CID 时，本地起 Kubo 节点偏重，直接用浏览器从网关下大文件容易中断，也无法下载整个目录。另外，部分私有网关（如 Pinata）习惯把 Token 拼在查询参数里，会留在浏览器历史和下载记录中。

CidDock 用来通过公共或私有 IPFS 网关下载单个文件与目录，支持分段续传，并默认通过 HTTP Header 发送鉴权信息。

<p align="center">
  <img src="docs/images/desktop-preview.png" width="68%" alt="CidDock 桌面端" />
  &nbsp;
  <img src="docs/images/extension-popup.png" width="27%" alt="CidDock 浏览器扩展" />
</p>

## 功能

- **网关配置**：内置 `ipfs.io`、`dweb.link`、`w3s.link`、`4everland.io` 公共网关并支持并发测速；支持配置 Pinata、Filebase 或自建 Kubo 等私有网关（可从完整带 Token 的 URL 拆分导入）。
- **分段下载与续传**：支持最高 8 路 HTTP Range 并发下载（公共网关默认限制为 2 路以减少 429）、`.part` 断点续传、429 降并发退避、定期刷盘、全局限速与系统托盘。
- **目录与路径处理**：支持 UnixFS 目录 CID 递归下载并保留目录结构、多行批量入队、`/ipns/` 解析，以及对无扩展名文件按文件头魔数补全后缀。
- **鉴权与存储**：默认使用 HTTP 请求头传递密钥，不拼接到 URL；私有网关模式拦截跨源重定向；日志与诊断包自动脱敏。桌面端密钥经 Windows DPAPI（CurrentUser）加密存储；浏览器扩展默认依赖扩展存储隔离，可选开启主密码加密（PBKDF2-SHA256 600,000 次 + AES-256-GCM）。详细威胁模型与边界见 [SECURITY.md](SECURITY.md)。
- **浏览器扩展**：不注入常驻内容脚本，点击图标时扫描当前页面中的 CID 与文件名，可直接触发下载或复制到桌面端。
- **界面**：中/英文切换，4 套配色主题。

### 当前限制

- 目前是网关下载客户端，不是完整的去信任 P2P 节点。现阶段仅在落盘前对单块 CIDv1 `raw`（codec `0x55`）做流式 SHA-256 校验；完整的 IPIP-402 CARv1 全 DAG 流式校验与本地 IPNS 验签见 [docs/RFC-TRUSTLESS-V1.md](docs/RFC-TRUSTLESS-V1.md)。
- 发布包未进行商业 Authenticode 代码签名，首次运行可能触发 Windows SmartScreen 提示。

## 下载

从 [Releases](https://github.com/nauygnaf/ciddock/releases/latest) 获取（支持 Windows 10 1809+ / Windows 11 64 位）：

| 文件 | 说明 |
|---|---|
| `CidDock-Setup-x.x.x-win-x64-fd.exe` | 轻量安装包（约 6 MB），需要 .NET 8 Desktop Runtime，缺失时安装向导会引导下载 |
| `CidDock-Setup-x.x.x-win-x64.exe` | 完整安装包（约 69 MB），内置运行时 |
| `CidDock.exe` | 绿色单文件版（约 75 MB），免安装 |
| `CidDock-Extension.zip` | Chrome / Edge 扩展，解压后在扩展管理页开启开发者模式并加载已解压的扩展程序 |
| `SHA256SUMS.txt` | 各文件 SHA-256 校验值 |

> 若 Windows 10 精简版缺少 WebView2 Runtime，启动时会提示安装；未签名程序触发 SmartScreen 时，核对 `SHA256SUMS.txt` 后可在「更多信息」中选择运行，或自行从源码编译。

## 使用

1. 启动后默认使用内置公共网关，在「下载队列」粘贴单行或多行内容即可开始：

```text
QmXoypizjW3WknFiJnKLwHCnL72vedxjQkDDP1mXWo6uco
bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi
ipfs://bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi/video.mp4
https://ipfs.io/ipfs/bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi
/ipns/k51qzi5uqu5...
```

2. 如需使用私有网关，在「网关与安全」中填写域名与 Token，测试连通后保存。
3. 如需浏览器扩展扫描本地打开的 `.html` 文件，在扩展「详细信息」中启用「允许访问文件网址」。

## 从源码编译

需要 Windows 10/11 (x64)、[.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 和 Node.js 20+（扩展测试）。

```powershell
# 桌面端编译与测试
dotnet build CidDock.sln -c Release -warnaserror
dotnet test CidDock.sln -c Release --no-build

# 浏览器扩展测试
cd extension
npm ci
npm test

# 打包（默认自包含；加 -FrameworkDependent 生成轻量版）
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1
```

其他文档：[SECURITY.md](SECURITY.md) · [CHANGELOG.md](CHANGELOG.md) · [docs/SIGNING.md](docs/SIGNING.md) · [docs/RFC-TRUSTLESS-V1.md](docs/RFC-TRUSTLESS-V1.md)

## 许可

[MIT](LICENSE)。安全问题请通过 [GitHub Private Vulnerability Reporting](https://github.com/nauygnaf/ciddock/security/advisories/new) 报告。
