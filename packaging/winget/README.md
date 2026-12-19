# Winget Packaging Guide for CidDock

This folder provides manifest templates for submitting CidDock to [`microsoft/winget-pkgs`](https://github.com/microsoft/winget-pkgs).

## Recommended Submission Flow

1. Wait for a tagged GitHub Release (e.g. `v0.3.0`) to finish publishing `SHA256SUMS.txt`.
2. Copy the SHA-256 of `CidDock-Setup-<ver>-win-x64-fd.exe` (lightweight installer) or `CidDock-Setup-<ver>-win-x64.exe` (self-contained installer) from `SHA256SUMS.txt`.
3. Install [`wingetcreate`](https://github.com/microsoft/winget-create) or submit a PR to `microsoft/winget-pkgs` under `manifests/n/nauygnaf/CidDock/<version>/`:
   ```powershell
   wingetcreate new https://github.com/nauygnaf/ciddock/releases/download/v0.3.0/CidDock-Setup-0.3.0-win-x64.exe
   ```
4. For the lightweight `-fd.exe` variant, declare `Microsoft.DotNet.DesktopRuntime.8` under `Dependencies.PackageDependencies` so `winget` installs the .NET 8 Desktop Runtime automatically before launching setup.
