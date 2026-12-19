<#
.SYNOPSIS
    CidDock Windows one-click build, test, publish, optional Authenticode signing,
    Inno Setup packaging, and SHA-256 checksum generation script.

.DESCRIPTION
    Publish mode defaults to self-contained (single-file, bundled .NET 8 runtime,
    ~78 MB, runs on any Windows 10 1809+ x64 without preinstalled .NET).
    Pass -FrameworkDependent to build the smaller single-file variant (~25 MB)
    that requires the .NET 8.0 Desktop Runtime (x64) on the target machine.
    Inno Setup receives /DFrameworkDependent for the framework-dependent build,
    which adds the runtime check and a -fd installer file name suffix.

    WPF does not support trimming (PublishTrimmed), so both variants keep the
    full managed assemblies; EnableCompressionInSingleFile is enabled as well,
    which is why further size reduction is not available without dropping WPF.

.EXAMPLE
    .\scripts\build-release.ps1
    .\scripts\build-release.ps1 -FrameworkDependent
    .\scripts\build-release.ps1 -SelfContained -UpdateRootExe
    .\scripts\build-release.ps1 -SignCertThumbprint "<THUMBPRINT>"
#>
[CmdletBinding()]
param(
    [switch]$SelfContained = $false,
    [switch]$FrameworkDependent = $false,
    [switch]$UpdateRootExe = $true,
    [switch]$SkipTests = $false,
    [string]$SignCertThumbprint = "",
    [switch]$SelfSignTest = $false,
    [string]$TimestampServer = "http://timestamp.digicert.com"
)

$ErrorActionPreference = 'Stop'
if ($SelfContained -and $FrameworkDependent) {
    throw "Cannot specify both -SelfContained and -FrameworkDependent."
}
$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$PublishDir = Join-Path $RepoRoot "dist\publish"
$ChecksumsPath = Join-Path $RepoRoot "dist\SHA256SUMS.txt"

function Find-SignTool {
    $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $kitsRoot = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (Test-Path $kitsRoot) {
        return Get-ChildItem $kitsRoot -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1 -ExpandProperty FullName
    }
    return $null
}

function Find-Iscc {
    $candidates = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    )
    foreach ($p in $candidates) {
        if (Test-Path $p) { return $p }
    }
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Invoke-SignFile([string]$FilePath) {
    if (-not $SignCertThumbprint -and -not $SelfSignTest) { return }

    if ($SelfSignTest) {
        $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
            Where-Object { $_.Subject -eq "CN=CidDock Dev Test" } |
            Select-Object -First 1
        if (-not $cert) {
            $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject "CN=CidDock Dev Test" -CertStoreLocation "Cert:\CurrentUser\My"
        }
        $res = Set-AuthenticodeSignature -FilePath $FilePath -Certificate $cert -HashAlgorithm SHA256
        if ($res.Status -eq 'UnknownError') { throw "Self-signing failed for $FilePath" }
        Write-Host "[SIGN] Self-signed (dev test): $FilePath ($($res.Status))"
        return
    }

    $signtool = Find-SignTool
    if ($signtool) {
        & $signtool sign /fd SHA256 /td SHA256 /tr $TimestampServer /sha1 $SignCertThumbprint /d "CidDock IPFS Gateway Downloader" $FilePath
        if ($LASTEXITCODE -ne 0) { throw "signtool failed for $FilePath" }
        & $signtool verify /pa $FilePath
        if ($LASTEXITCODE -ne 0) { throw "signtool verify failed for $FilePath" }
        Write-Host "[SIGN] Authenticode signed via signtool: $FilePath"
    } else {
        $cert = Get-ChildItem Cert:\CurrentUser\My\$SignCertThumbprint -ErrorAction SilentlyContinue
        if (-not $cert) { $cert = Get-ChildItem Cert:\LocalMachine\My\$SignCertThumbprint -ErrorAction Stop }
        $res = Set-AuthenticodeSignature -FilePath $FilePath -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampServer
        if ($res.Status -ne 'Valid') { throw "Set-AuthenticodeSignature failed ($($res.Status)) for $FilePath" }
        Write-Host "[SIGN] Authenticode signed via PowerShell: $FilePath"
    }
}

Push-Location $RepoRoot
try {
    if (-not $SkipTests) {
        Write-Host "=== 1/4 Building solution (-warnaserror) & running xUnit tests ==="
        dotnet build CidDock.sln -c Release -warnaserror
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        dotnet test CidDock.sln -c Release --no-build
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        Write-Host "=== 2/4 Running extension Jest tests ==="
        Push-Location (Join-Path $RepoRoot "extension")
        npm test
        $extCode = $LASTEXITCODE
        Pop-Location
        if ($extCode -ne 0) { exit $extCode }
    }

    # Default is self-contained; -FrameworkDependent opts into the small variant.
    $scArg = if ($FrameworkDependent) { "false" } else { "true" }
    $modeLabel = if ($scArg -eq "true") {
        "self-contained, single-file (~78MB, no .NET prerequisite)"
    } else {
        "framework-dependent, single-file (~25MB, requires .NET 8.0 Desktop Runtime x64)"
    }
    Write-Host "=== 3/4 Publishing Windows single-file CidDock.exe ($modeLabel) ==="
    if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
    $publishArgs = @(
        "publish", "src/desktop/CidDock.csproj",
        "-c", "Release",
        "-r", "win-x64",
        "--self-contained", $scArg,
        "-p:PublishSingleFile=true",
        "-p:DebugType=none",
        "-p:DebugSymbols=false",
        "-o", $PublishDir
    )
    if ($scArg -eq "true") {
        # Native libraries are only bundled in the self-contained build.
        $publishArgs += "-p:IncludeNativeLibrariesForSelfExtract=true"
        $publishArgs += "-p:EnableCompressionInSingleFile=true"
    }
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $exePath = Join-Path $PublishDir "CidDock.exe"
    Invoke-SignFile $exePath

    if ($UpdateRootExe) {
        if ($scArg -eq "true") {
            Copy-Item $exePath (Join-Path $RepoRoot "CidDock.exe") -Force
            Write-Host "[PUBLISH] Updated root CidDock.exe ($((Get-Item $exePath).Length) bytes)"
        } else {
            Write-Host "[INFO] Skipped updating root CidDock.exe in -FrameworkDependent mode (requires WebView2Loader.dll alongside exe; see dist\publish)."
        }
    }

    Write-Host "=== 4/4 Packaging installer (if Inno Setup is installed) & computing SHA-256 ==="
    $artifacts = @($exePath)
    $iscc = Find-Iscc
    if ($iscc) {
        $isccArgs = @()
        if ($scArg -eq "false") { $isccArgs += "/DFrameworkDependent" }
        $isccArgs += (Join-Path $RepoRoot "installer\CidDock.iss")
        & $iscc @isccArgs
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        $setupExe = Get-ChildItem (Join-Path $RepoRoot "installer\Output\CidDock-Setup-*.exe") |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1 -ExpandProperty FullName
        if ($setupExe) {
            Invoke-SignFile $setupExe
            $artifacts += $setupExe
        }
    } else {
        Write-Host "[INFO] Inno Setup (ISCC.exe) not found locally; skipped .exe installer compile (automated in .github/workflows/release.yml)."
    }

    $lines = foreach ($a in $artifacts) {
        $hash = (Get-FileHash -Path $a -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $(Split-Path $a -Leaf)"
    }
    Set-Content -Path $ChecksumsPath -Value $lines -Encoding UTF8
    Write-Host "=== Release artifacts & SHA-256 ==="
    $lines | ForEach-Object { Write-Host "  $_" }
}
finally {
    Pop-Location
}
