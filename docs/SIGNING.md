# CidDock.exe Windows 代码签名指南

未签名的 Windows 可执行文件在用户首次下载运行时会触发 **Microsoft Defender SmartScreen** 拦截提示（“Windows 已保护你的电脑”）。正式发布至 GitHub Releases 或企业内网分发前，建议对 `CidDock.exe` 与安装包（`CidDock-Setup-*.exe`）进行 Authenticode 代码签名。

---

## 1. 证书选择建议

| 证书类型 | 特点 | 适用场景 |
|---|---|---|
| **EV 代码签名证书**（硬件 Token / 云 HSM，如 DigiCert、Sectigo、Azure Trusted Signing） | 几乎可立即消除 SmartScreen 警告，私钥不可导出 | 面向公众的正式版本发布（强烈推荐） |
| **OV 标准代码签名证书**（自 2023-06 起亦要求 HSM/硬件介质） | 需随下载量逐步累积 SmartScreen 信誉 | 个人/小团队公开分发 |
| **Azure Trusted Signing** | 云端托管按月计费、免实体 USB Key、与 GitHub Actions 集成便捷 | 现代 CI/CD 自动化发布 |
| **自签名证书** | 仅在手动导入受信任根证书的测试机生效，公网用户仍会被拦截 | 本地开发与内网自测 |

---

## 2. 发布构建命令（单文件自包含或框架依赖）

```powershell
# 框架依赖发布（需系统已安装 .NET 8 Desktop Runtime，体积小）
dotnet publish src/desktop/CidDock.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist/framework-dependent

# 自包含单文件发布（无需预装 .NET 8，开箱即用，推荐对外分发）
dotnet publish src/desktop/CidDock.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist/self-contained
```

---

## 3. 使用 `signtool.exe` 签名（Authenticode + RFC 3161 时间戳）

`signtool.exe` 包含在 Windows 10/11 SDK 中（通常位于 `C:\Program Files (x86)\Windows Kits\10\bin\<version>\x64\signtool.exe`）。

### 3.1 使用硬件 Token / 证书存储区签名（推荐）
```powershell
signtool sign `
  /fd SHA256 `
  /td SHA256 `
  /tr http://timestamp.digicert.com `
  /sha1 "<YOUR_CERT_THUMBPRINT>" `
  /d "CidDock IPFS Gateway Downloader" `
  /du "https://github.com/<your-org>/ciddock" `
  dist/self-contained/CidDock.exe
```

### 3.2 使用 PFX 证书文件签名（仅用于受控构建机或测试）
```powershell
signtool sign `
  /f "<PATH_TO_CERT>.pfx" `
  /p "<CERT_PASSWORD_FROM_ENV>" `
  /fd SHA256 `
  /td SHA256 `
  /tr http://timestamp.digicert.com `
  dist/self-contained/CidDock.exe
```

### 3.3 验证签名完整性
```powershell
signtool verify /pa /v dist/self-contained/CidDock.exe
```
确认输出包含 `Successfully verified` 且时间戳有效，这样即使证书过期后历史版本的签名依然有效。

---

## 4. 本地自签名测试（仅限本机开发验证）

```powershell
# 生成测试证书（切勿用于公网分发）
$cert = New-SelfSignedCertificate `
  -Type CodeSigningCert `
  -Subject "CN=CidDock Dev Test" `
  -CertStoreLocation "Cert:\CurrentUser\My"

# 使用该证书签名
Set-AuthenticodeSignature -FilePath "dist/self-contained/CidDock.exe" -Certificate $cert -HashAlgorithm SHA256
```

---

## 5. 安装包签名顺序

如使用 `installer/CidDock.iss` 生成 Inno Setup 安装包，**务必先签内部 `CidDock.exe`，编译安装包后再签外层 `CidDock-Setup-*.exe`**，确保安装阶段与运行阶段均具备完整签名链。
