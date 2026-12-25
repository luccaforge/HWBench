; Compilado por tools\build-installer.ps1, que informa AppVersion, SourceExe e OutputDir.
#ifndef AppVersion
  #error Use tools\build-installer.ps1 para gerar o instalador.
#endif

[Setup]
; Não mude o AppId: é por ele que uma versão nova atualiza a instalada.
AppId={{0BF2C46F-7C47-411D-B5F6-7F100645E922}
AppName=HWBench
AppVersion={#AppVersion}
AppVerName=HWBench {#AppVersion}
AppPublisher=lucca.dev
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\HWBench
DisableProgramGroupPage=yes
DisableDirPage=auto
; Instala só para o usuário atual, sem pedir administrador.
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Os mesmos mutexes de App.xaml.cs: evita trocar o programa durante uma gravação.
AppMutex=Local\HWBench,Local\HWBench_Demo
SetupIconFile=..\src\HWBench.App\app.ico
UninstallDisplayIcon={app}\HWBench.exe
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=HWBench-Setup

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "HWBench.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\HWBench"; Filename: "{app}\HWBench.exe"
Name: "{autodesktop}\HWBench"; Filename: "{app}\HWBench.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\HWBench.exe"; Description: "{cm:LaunchProgram,HWBench}"; Flags: nowait postinstall skipifsilent
; Usado pelo botão "Reiniciar e atualizar" do próprio programa.
Filename: "{app}\HWBench.exe"; Flags: nowait; Check: Reopen

[UninstallDelete]
; Só o cache da interface, as configurações e as atualizações baixadas. Os registros do usuário ficam.
Type: files; Name: "{localappdata}\HWBench\config.json"
Type: files; Name: "{localappdata}\HWBench\demo\config.json"
Type: files; Name: "{localappdata}\HWBench\erros.log"
Type: files; Name: "{localappdata}\HWBench\demo\erros.log"
Type: filesandordirs; Name: "{localappdata}\HWBench\atualizacao"
Type: filesandordirs; Name: "{localappdata}\HWBench\webview"
Type: filesandordirs; Name: "{localappdata}\HWBench\demo\webview"

[Code]
const
  WebView2Key = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';

function Reopen: Boolean;
begin
  Result := ExpandConstant('{param:REABRIR|0}') = '1';
end;

function HasVersion(Root: Integer; Key: String): Boolean;
var
  Version: String;
begin
  Result := RegQueryStringValue(Root, Key, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0');
end;

function WebView2Installed: Boolean;
begin
  Result := HasVersion(HKLM32, 'SOFTWARE\' + WebView2Key) or HasVersion(HKCU, 'Software\' + WebView2Key);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and not WebView2Installed then
    if SuppressibleMsgBox('O HWBench precisa do Microsoft Edge WebView2 Runtime, que não foi encontrado neste PC.' + #13#10#13#10 +
        'Abrir a página de download da Microsoft?', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;
