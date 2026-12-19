; CidDock Windows Installer Script (Inno Setup 6+)
;
; Build both publish variants with scripts/build-release.ps1:
;   1. .\scripts\build-release.ps1                  -> self-contained (~78 MB, default)
;      .\scripts\build-release.ps1 -FrameworkDependent -> framework-dependent (~25 MB)
;   2. (Optional) Sign dist/publish/CidDock.exe per docs/SIGNING.md
;   3. iscc installer/CidDock.iss
;      iscc /DFrameworkDependent installer/CidDock.iss   (framework-dependent variant)
;
; The framework-dependent variant additionally checks for the .NET 8.0 Desktop
; Runtime during setup and produces a CidDock-Setup-<version>-win-x64-fd.exe file;
; it is intended for users who already have (or prefer to install) the runtime.

#define MyAppName "CidDock"
#define MyAppVersion "0.2.1"
#define MyAppPublisher "CidDock Project"
#define MyAppExeName "CidDock.exe"

#ifndef BuildSuffix
  #ifdef FrameworkDependent
    #define BuildSuffix "-fd"
  #else
    #define BuildSuffix ""
  #endif
#endif

#define MyAppDownloadUrl "https://dotnet.microsoft.com/download/dotnet/8.0"

[Setup]
AppId={{7E4A9D62-2F1E-4C4B-9C1B-8D67E92A4C01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename=CidDock-Setup-{#MyAppVersion}-win-x64{#BuildSuffix}
SetupIconFile=..\src\desktop\Assets\app.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes
RestartApplications=no

[Languages]
#if FileExists(AddBackslash(CompilerPath) + "Languages\ChineseSimplified.isl")
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
#else
Name: "english"; MessagesFile: "compiler:Default.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式(&D)"; GroupDescription: "附加任务:"; Flags: unchecked

[Files]
Source: "..\dist\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent

[Code]
function HasDotNet8InKey(RootKey: Integer; SubKeyName: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, SubKeyName, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('8.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsDotNet8DesktopRuntimeInstalled(): Boolean;
var
  SharedFxKey: String;
begin
  SharedFxKey := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  Result := HasDotNet8InKey(HKLM64, SharedFxKey) or HasDotNet8InKey(HKLM, SharedFxKey);
end;

function IsWebView2Installed(): Boolean;
var
  Ver: String;
begin
  Result :=
    RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Ver) or
    RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Ver) or
    RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Ver);
  if Result and ((Ver = '') or (Ver = '0.0.0.0')) then
    Result := False;
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
#ifdef FrameworkDependent
  if not IsDotNet8DesktopRuntimeInstalled() then
  begin
    if MsgBox(
      '此安装包为「依赖框架（Framework-dependent）」版本，CidDock 需要本机已安装 .NET 8.0 Desktop Runtime (x64)。' + #13#10 +
      '当前未检测到该运行时。是否现在打开微软官方下载页？' + #13#10 +
      '（点击「否」仍可继续安装，但程序将无法启动）',
      mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', '{#MyAppDownloadUrl}', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    end;
  end;
#endif
  if not IsWebView2Installed() then
  begin
    if MsgBox(
      '未检测到 Microsoft Edge WebView2 Runtime。CidDock 界面依赖该系统组件。' + #13#10 +
      '是否先打开微软官方页面下载安装？（点击「否」可继续安装，首次启动 CidDock 时也会提示下载）',
      mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://developer.microsoft.com/en-us/microsoft-edge/webview2/#download-section', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    end;
  end;
end;
