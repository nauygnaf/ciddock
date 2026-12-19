<div align="center">

# CidDock

**像用迅雷一样下载 IPFS 文件 — 安全、高速、不泄露密钥**

Windows 桌面高速下载器 + Chrome / Edge 浏览器一键捕获插件

[![Release](https://img.shields.io/github/v/release/nauygnaf/ciddock?style=flat-square&label=最新版本&color=002FA7)](https://github.com/nauygnaf/ciddock/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/nauygnaf/ciddock/ci.yml?style=flat-square&label=CI)](https://github.com/nauygnaf/ciddock/actions/workflows/ci.yml)
[![Platform](https://img.shields.io/badge/系统支持-Windows%2010%2F11%20(64位)-0078D4?style=flat-square)](https://github.com/nauygnaf/ciddock/releases)
[![Browser](https://img.shields.io/badge/浏览器插件-Chrome%20%7C%20Edge%20(MV3)-10B981?style=flat-square)](https://github.com/nauygnaf/ciddock/releases)
[![License](https://img.shields.io/badge/开源协议-MIT-64748B?style=flat-square)](LICENSE)

简体中文 | [English](README.en.md)

[立即下载](#一分钟下载安装) · [3 步快速上手](#3-步快速上手小白必看) · [核心亮点](#为什么用-ciddock) · [常见问题](#常见问题-faq) · [安全架构](SECURITY.md)

</div>

---

> [!TIP]
> **还没用过 IPFS？一句话看懂 CidDock 是干什么的：**
> 网上很多资源只给了一串 `Qm...` 或 `bafy...` 开头的编码（叫做 **CID**），直接用公共节点下载经常龟速甚至失败；如果你自己申请了私有网关（比如 Pinata），把密钥拼在链接里下载又怕泄露。
> **CidDock** 可以让你把这串编码直接粘贴进来，通过你自己的专属网关**多线程满速下载、支持断点续传和整个文件夹下载**，而且**下载记录里永远不留密钥**。

<p align="center">
  <img src="docs/images/desktop-preview.png" width="68%" alt="CidDock 桌面端：多线程下载队列与实时带宽波形仪" />
  &nbsp;
  <img src="docs/images/extension-popup.png" width="27%" alt="CidDock 浏览器插件：一键抓取网页 CID" />
</p>

---

## 为什么用 CidDock？

| 常见痛点 | CidDock 的解决方案 |
|---|---|
| 公共 IPFS 网关太慢、大文件下到一半断掉 | 支持配置专属网关，**大文件自动 8 线程并发加速 + 断点续传**，断网/重启软件都能接着下 |
| 别人发来一个文件夹 CID，几十个文件点到手酸 | **自动识别文件夹**，一键展开全部子目录并保留原有文件夹结构落盘 |
| 网页里嵌了一堆 IPFS 链接，一个个复制太麻烦 | **配套浏览器插件**：点一下图标自动抓出当前网页全部 CID 和文件名，勾选批量下 |
| 怕网关密钥（Token）泄露在浏览器下载记录里 | 默认通过 **HTTP 请求头**鉴权，浏览器 `Ctrl+J` 下载历史里干干净净，绝不出现密钥 |
| 下下来的文件没有后缀名（打不开） | **自动嗅探文件头魔数**，自动补全 `.mp4` / `.pdf` / `.zip` / `.png` 等真实后缀 |

### 和现有方案比

| | 浏览器直接打开网关链接 | IPFS Desktop / Kubo 节点 | **CidDock** |
|---|---|---|---|
| 需要运行本地节点 | 否 | 是（占用带宽与磁盘） | **否** |
| 多线程分段下载 / 断点续传 | 否 | 否（P2P 拉块） | **是** |
| 整个文件夹保留目录结构 | 否 | 是 | **是** |
| 私有网关 Token 不进入下载历史 | 否（拼在 URL 里） | 不适用 | **是（Header 鉴权）** |
| 网页批量抓取 CID | 否 | 否 | **是（浏览器插件）** |

> CidDock 开箱即用内置公共 IPFS 网关（支持一键测速自动选最快），也支持配置自己的 Pinata / 自建专属网关；对单块 CIDv1 `raw` 文件在落盘前自动做 SHA-256 哈希验块，完整的 Trustless CARv1 全 DAG 校验见 [`docs/RFC-TRUSTLESS-V1.md`](docs/RFC-TRUSTLESS-V1.md)。

---

## 一分钟下载安装

前往右侧 **[Releases 发布页](https://github.com/nauygnaf/ciddock/releases/latest)**，按你的需求选择文件：

### 1. Windows 桌面端（推荐下大文件 / 文件夹 / 断点续传）

| 文件名 | 适合谁 | 说明 |
|---|---|---|
| `CidDock-Setup-x.x.x-win-x64-fd.exe` | **已装 .NET 8 桌面运行时的用户（轻量推荐）** | 体积更小（约 20 MB），安装时自动检测并引导缺失的运行时 |
| `CidDock-Setup-x.x.x-win-x64.exe` | **不想折腾运行环境的绝大多数用户** | 一键安装向导，内置完整运行环境，装完即用 |
| `CidDock.exe` | 喜欢绿色免安装的用户 | 单个可执行文件，双击直接运行，无需安装 |

> 系统要求：Windows 10（1809 及以上）或 Windows 11（64 位）。

### 2. Chrome / Edge 浏览器插件（适合边逛网页边一键抓取下载）

1. 在 Releases 页面下载 `CidDock-Extension.zip` 并**解压到一个固定文件夹**（以后不要删这个文件夹）。
2. 打开浏览器地址栏，输入并回车：
   - **Edge**：`edge://extensions`
   - **Chrome**：`chrome://extensions`
3. 打开页面上的 **「开发者模式」** 开关。
4. 点击 **「加载已解压的扩展程序」**，选择刚刚解压出来的文件夹，然后点击浏览器右上角拼图图标把 **CidDock** 固定到工具栏，安装完成！
   - *如需扫描本地保存的 `.html` 网页，请在扩展卡片点「详细信息」并开启「允许访问文件网址」。*

---

## 3 步快速上手（小白必看）

### 第 1 步：准备一个 IPFS 网关（以 Pinata 为例）

- **如果你已有私有网关**（如 Pinata、Filebase、自建 Kubo 等）：准备好你的**网关域名**（例如 `https://xxx.mypinata.cloud`）和 **Gateway Token**。
  - *手里只有一条完整的 `?pinataGatewayToken=...` 链接？不用手动切，在设置页点 **「从完整链接自动拆分填入」** 粘进去即可自动填好！*
- **如果你还没有私有网关**：可以在 [Pinata](https://app.pinata.cloud/) 免费注册账号 → 左侧菜单进入 **Gateways** → 即可看到自己的专属域名，点击 **Gateway Access Controls** 创建一个 Gateway Key（Token）。
- *只想先体验一下？也可以先填一个公共网关（如 `https://dweb.link`），并将鉴权协议选为 **「公开网关（无需密钥）」**。*

### 第 2 步：在 CidDock 里填入并测试连通性

1. 打开 CidDock，点击顶部 **「网关与安全」**（浏览器插件点弹窗右上角设置图标）。
2. 填入你的 **专属网关域名** 和 **Gateway Token**（Pinata 用户鉴权协议保持默认的 `Pinata Header` 即可）。
3. 点击 **「测试连通性」** → 看到绿色成功提示后，点击 **「保存并加密」**（浏览器插件点 **「授权域名并加密保存 →」** 并允许浏览器域名授权提示）。

> 你的密钥会通过 Windows 系统级加密（DPAPI）锁定在当前电脑的当前账户下，别人把配置文件拷走也解不开。

### 第 3 步：粘贴链接，开始下载！

回到 **「下载队列」**，直接粘贴以下**任意格式**（支持一次粘贴多行批量下载）：

```text
QmXoypizjW3WknFiJnKLwHCnL72vedxjQkDDP1mXWo6uco
bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi
ipfs://bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi/video.mp4
https://ipfs.io/ipfs/bafybeigdyrzt5sfp7udm7hu76uh7y26nf3efuylqabf3oclgtqy55fbzdi
/ipns/k51qzi5uqu5...
```

点击 **「开始下载」**，就能看到实时进度条、速度、剩余时间，随时可以**暂停 / 继续 / 限速**。

---

## 常见问题 FAQ

<details>
<summary><b>1. 双击运行弹出蓝色窗口「Windows 已保护你的电脑」怎么办？</b></summary>

这是因为开源免费软件没有购买昂贵的商业 EV 代码签名证书，Windows Defender SmartScreen 会对新发布的程序弹出常规提醒，**并不代表有病毒**。
- 请确认你是从本仓库官方 **Releases** 页面下载的，并可核对附带的 `SHA256SUMS.txt`；
- 点击弹窗里的 **「更多信息」→「仍要运行」** 即可正常打开；
- 不放心也可以直接下载本仓库源码自行编译。

</details>

<details>
<summary><b>2. 提示「缺少 WebView2 Runtime」怎么办？</b></summary>

Windows 11 默认已内置；部分精简版 Windows 10 如果缺少该微软官方组件，CidDock 首次启动会自动弹出提示并带你打开微软官方下载页，安装微软 Evergreen WebView2 Runtime 后重启即可。

</details>

<details>
<summary><b>3. 浏览器插件为什么点图标才扫描网页？</b></summary>

为了极致隐私与性能，CidDock **不会**在后台偷偷读取你浏览的每个网页。只有当你主动点击工具栏的 CidDock 图标时，它才会临时扫描当前这一个标签页。如果你给敏感设备设置了**主密码模式**，关闭浏览器后密钥会自动上锁。

</details>

<details>
<summary><b>4. 如果我怀疑自己的网关 Token 泄露了怎么办？</b></summary>

1. **立刻去网关服务商后台（如 Pinata）吊销/重新生成旧 Token**（最关键）；
2. 在 CidDock 桌面端或插件设置页覆盖保存新 Token；
3. 建议在浏览器插件设置页勾选启用 **「主密码静态加密（600k PBKDF2）」**。

</details>

<details>
<summary><b>5. 桌面端和浏览器插件应该用哪个？</b></summary>

- **下大文件（几百 MB ~ 数十 GB）、下整个文件夹、需要多线程加速和断点续传、需要限速** → 用 **Windows 桌面端**；
- **刷网页时顺手把页面里的图片/文档/单个视频快速保存下来** → 用 **浏览器插件**。
两者风格与安全机制一致，配合使用体验最佳。

</details>

---

## 安全设计一览

CidDock 从第一行代码起就按「零密钥泄露」原则设计，完整威胁模型详见 [SECURITY.md](SECURITY.md)：

- **桌面端密钥存储**：Windows DPAPI（CurrentUser）静态加密存于 `%LocalAppData%\CidDock\vault.json`，前端界面永不接触明文密钥，日志与诊断包全链路自动脱敏。
- **浏览器插件存储**：支持「扩展沙箱隔离」（默认，依赖浏览器扩展存储隔离，网页无法读取）与「主密码静态加密（PBKDF2-SHA256 600,000 次迭代 + AES-256-GCM + 解锁失败指数退避，推荐敏感设备开启）」双模式。
- **防跨源窃密与路径穿越**：双端均禁用跨源自动重定向（防止恶意网关 302 骗走 Token），所有子路径逐段编码并拦截 `..` 等穿越片段。

---

## 开发者构建指南

<details>
<summary>点击展开目录结构、本地编译与打包命令</summary>

### 目录结构
```text
ciddock/
├── CidDock.sln              # .NET 8 解决方案（桌面端 + xUnit 测试工程）
├── src/desktop/             # 桌面端 C# (.NET 8 WPF + WebView2) 源码
├── tests/CidDock.Tests/     # 桌面端 xUnit 自动化测试
├── extension/               # Chrome / Edge MV3 浏览器插件 + Jest 测试
├── installer/CidDock.iss    # Inno Setup Windows 安装包脚本
├── scripts/build-release.ps1# 一键构建、测试、发布与 SHA-256 脚本
├── docs/SIGNING.md          # Windows 代码签名与发布指南
├── SECURITY.md              # 安全架构与 STRIDE 威胁模型
└── CHANGELOG.md             # 版本更新日志
```

### 环境要求
- Windows 10/11 (x64) + [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- Node.js 20+（仅运行浏览器扩展测试需要）

### 编译与测试
```powershell
# 桌面端：零警告编译并运行全部 xUnit 自动化测试
dotnet build CidDock.sln -c Release -warnaserror
dotnet test CidDock.sln -c Release --no-build

# 浏览器扩展：运行全部 Jest 单元测试
cd extension
npm ci
npm test
```

### 一键打包发布
```powershell
# 默认：自包含单文件（~78 MB，用户免装 .NET）+ 自动生成 SHA-256 与 Inno Setup 安装包
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1

# 依赖框架版（~25 MB，需本机已装 .NET 8.0 Desktop Runtime x64）
powershell -ExecutionPolicy Bypass -File scripts/build-release.ps1 -FrameworkDependent
```

代码签名指引请见 [docs/SIGNING.md](docs/SIGNING.md)。

</details>

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源，欢迎 Star、提 Issue 或提交 Pull Request！

安全漏洞请勿公开提 Issue，请通过 [GitHub 私密漏洞报告](https://github.com/nauygnaf/ciddock/security/advisories/new) 提交。
