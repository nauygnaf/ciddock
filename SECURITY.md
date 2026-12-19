# CidDock 安全策略与威胁模型（Security & Threat Model）

本文档说明 CidDock（Windows 桌面端 + Chrome/Edge MV3 浏览器扩展）的安全设计、信任边界、STRIDE 威胁分析、已知残余风险及安全漏洞报告流程。

---

## 1. 核心安全不变量（Security Invariants）

1. **Token 静态密文存储**
   - **桌面端**：网关密钥通过 Windows DPAPI（`DataProtectionScope.CurrentUser` + 应用专属 Entropy）加密后以 `dpapi:v1:<base64>` 形式保存于 `%LocalAppData%\CidDock\vault.json`（含 `schemaVersion` 与跨进程锁保护）。配置文件拷贝至其他机器或 Windows 账户后无法解密。
   - **浏览器扩展**：
     - **默认模式**：存于扩展私有 `chrome.storage.local`（网页脚本不可读、不同步云端）。数据以 AES-256-GCM 包裹，但加密密钥同样保存在 `chrome.storage.local` 中，**这一层仅防止明文被随手读到（混淆），安全性实际依赖浏览器的扩展存储隔离**；能读取浏览器 Profile 目录的本机进程可以还原 Token。
     - **主密码模式（推荐）**：PBKDF2-HMAC-SHA256（**600,000 次迭代**，128-bit 随机盐）派生 AES-256-GCM 密钥；会话密钥仅暂存于内存态 `chrome.storage.session`，浏览器关闭即失效，解锁失败触发指数退避（1s → 30s）。
2. **URL 零密钥传输**
   - 桌面端与扩展端默认通过 HTTP 请求头（`x-pinata-gateway-token`、`Authorization: Bearer` 或自定义 Header）鉴权。
   - 浏览器扩展通过**单域名作用域的 `declarativeNetRequest` 会话规则（`modifyHeaders`）**仅对已授权网关的 `/ipfs/` 路径注入鉴权头，不再向 `chrome.downloads.download({ headers })` 传密钥：即使网关在正式 GET 请求中发生跨源 3xx 重定向（如 302 跳转至第三方 CDN），目标域名不匹配 `requestDomains`，浏览器网络栈天然不会附带任何自定义鉴权头；下载历史（`Ctrl+J`）中永远只记录干净 URL。所有活跃下载结束或保险箱锁定时自动清除会话规则。
   - `PinataQueryLegacy` 仅作为桌面端旧网关兼容选项，UI 显式警告且默认不启用。
3. **全链路脱敏（Scrub）**
   - WebView UI、错误弹窗、历史记录、滚动日志文件（`%LocalAppData%\CidDock\logs\`）及导出的诊断包（`.zip`）均强制经 `SecretStore.Scrub` 擦除明文及 URL 编码形态的 Token。
4. **最小权限与按需扫描**
   - 浏览器扩展不注入常驻内容脚本，仅用户主动点击图标时通过 `activeTab + scripting` 扫描当前活跃标签页；`host_permissions` 仅默认授权公开只读的 `https://delegated-ipfs.dev/*`（绝不携带用户密钥），专属网关域名经 `optional_host_permissions` 单域按需授权。

---

## 2. 保护资产与信任边界

### 核心资产
- 用户的私有 IPFS 网关 Token（如 Pinata Gateway Key / Bearer Token）。
- 用户本地文件系统完整性（避免路径穿越、同名并发覆盖、错位写入损坏文件）。
- WebView2 / 扩展后台特权能力（剪贴板读取、文件定位、网关下载）。

### 信任边界
| 编号 | 边界 | 安全控制 |
|---|---|---|
| **TB-1** | 本地多实例 / 多进程 ↔ `%LocalAppData%\CidDock\` | `Global\CidDock` 单实例互斥体 + 当前用户专属命名管道激活 + `vault.json` 跨进程命名 Mutex |
| **TB-2** | 桌面原生宿主 ↔ WebView2 前端 | 虚拟域 `https://app.ciddock.local` + 严格 CSP（响应头 + `<meta>`）+ 禁止外部导航与弹窗 + 禁 DevTools + 前端永不持明文 Token |
| **TB-3** | 下载引擎 / 扩展后台 ↔ 外部网关与路由 | `AllowAutoRedirect = false`（扩展 `redirect: 'manual'`；因浏览器只返回不透明重定向，扩展改用**不带任何鉴权头**的 HEAD 请求探明目标地址，确认同源后才携带 Token 重发，无法确认则失败关闭），手动同源（Scheme+Host+Port）重定向限制；`subPath` 逐段编码并拒绝 `..` / `\` / 控制字符；入队时冻结不可变 `GatewaySnapshot` |
| **TB-4** | 下载引擎 ↔ 本地下载目录 | `PathLock` 并发预留 + 单 `SafeFileHandle` / `RandomAccess.WriteAsync` + `Content-Range` 起点/终点/总长严格断言 + 写断点元数据前先 `Flush` 刷盘 + 对 CIDv1 `raw` 单块启用落盘前流式哈希验块 + 魔数嗅探后 `File.Move(overwrite: false)` 原子落盘 |
| **TB-5** | 不可信网页 DOM ↔ 扩展后台 | `content.js` 仅按需读取 DOM 文本与链接返回数据，零 Token 接触；`background.js` `onMessage` 严格校验 `sender.id` 与扩展页 URL 前缀 |

---

## 3. STRIDE 威胁分析摘要

| 威胁类型 | 典型攻击场景 | 缓解措施 |
|---|---|---|
| **Spoofing（仿冒）** | 恶意网页伪造消息调用扩展后台下载或读配置 | `background.js` 仅接受扩展自身页（popup/options）消息；桌面 `OnWebMessageReceived` 校验 `IsTrustedUri(e.Source)` |
| **Tampering（篡改）** | 恶意网关在 206 响应中返回错误 `Content-Range` 偏移破坏文件；多进程并发写坏 `vault.json` | 强制断言 `Content-Range` 起点 == 请求偏移且范围合法，否则重试/回退；`vault.json` 跨进程 Mutex + 随机临时文件原子替换 |
| **Repudiation（抵赖）** | 本地单用户工具，无多方操作需要审计 | 不适用；本地滚动日志（已脱敏）仅用于排障 |
| **Information Disclosure（信息泄露）** | 网关返回 302 跳转至第三方域窃取 `x-pinata-gateway-token`；错误日志或诊断包暴露 Token；子路径 `../` 越界访问网关其他端点 | 禁止跨 origin 重定向；全链路 `Scrub`（含明文与 URL 编码态）；`subPath` 解码校验拒绝 `..` 并逐段编码；URL 零密钥 |
| **Denial of Service（拒绝服务）** | 批量粘贴数十个 CID 瞬间建立上百连接触发网关 429 或耗尽句柄；主密码暴力破解 | 全局 `SemaphoreSlim` 并发任务上限（默认 3）+ 单 `SafeFileHandle` + 429 `Retry-After` 退避与 jitter；扩展主密码解锁指数退避 |
| **Elevation of Privilege（权限提升）** | WebView2 跳转到外部网页后利用 `chrome.webview` 桥接执行本地操作 | `NavigationStarting` 与 `NewWindowRequested` 阻断并交系统浏览器打开；严格 CSP `script-src 'self'; connect-src 'none'` |

---

## 4. 明确的非目标与残余风险

1. **同一 Windows 登录用户下的高权限本机恶意软件**：DPAPI（CurrentUser）与扩展默认模式均运行在当前用户权限下，无法抵御已在同账户执行的恶意进程（如内存转储、直接调用同用户 DPAPI 解密）。对高敏场景建议浏览器扩展开启**主密码模式（600k PBKDF2）**，并定期轮换网关 Token。
2. **传输层 HTTPS 强制与本地调试豁免**：桌面端与扩展端均已强制拦截“携带密钥的非本地明文 `http://` 网关”，仅豁免 `localhost` / `127.0.0.1` / `[::1]` 本地节点调试；若专属网关服务端自身被攻破，仍需在服务端及时吊销密钥。
3. **旧版 Query 兼容模式（`PinataQueryLegacy`）**：启用该模式保存时会强制二次确认警告，且日志/错误层具备结构化正则兜底脱敏，但网络沿途代理仍可能记录 URL 查询参数，仅用于不支持 Header 的老旧网关临时调试。
4. **内容完整性校验范围（v0.2.1 → v1.0 演进）**：桌面端已对直接指向单块的 **CIDv1 `raw`（codec `0x55`）** 在原子落盘前强制执行本地流式 SHA-256 / identity 哈希校验（不匹配立即拦截并删临时文件）；对于多块 UnixFS DAG 文件与目录（CIDv0 / `dag-pb`），完整的 IPIP-402 Trustless Gateway（CARv1）逐块校验规划于 `v1.0`（详见 `docs/RFC-TRUSTLESS-V1.md`）。
5. **IPNS 委托路由解析边界**：解析 `/ipns/k51...` 时通过 HTTPS 向官方 `delegated-ipfs.dev` 请求记录（绝不携带用户网关 Token，仅允许同源重定向，响应体限制 64 KB），客户端直接提取目标 `/ipfs/<CID>` 而不执行本地 Ed25519 密码学验签；高敏感内容建议直接使用不可变 `/ipfs/<CID>`。

---

## 5. 漏洞报告与应急响应

如发现安全漏洞，请勿在公开 Issue 中直接贴出可利用细节或真实密钥，请通过 [GitHub 私密漏洞报告](https://github.com/nauygnaf/ciddock/security/advisories/new) 提交，包含复现步骤与影响范围。若怀疑自身网关 Token 已泄露，请立即参照 [README 常见问题第 4 条](README.md#常见问题-faq) 执行轮换与撤销。
