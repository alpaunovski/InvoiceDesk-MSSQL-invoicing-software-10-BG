; InvoiceDesk Inno Setup script
; Configured for clean Windows 10/11 automated dependency installation & setup.
;
; Build steps:
;   1. Publish app: dotnet publish ..\InvoiceDesk\InvoiceDesk.csproj -c Release -r win-x64 --self-contained false -o ..\InvoiceDesk\bin\Release\net8.0-windows\win-x64\publish
;   2. Compile with Inno Setup 6+ Compiler (or run build-installer.ps1).

#define MyAppName "InvoiceDesk"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "InvoiceDesk"
#define MyAppExeName "InvoiceDesk.exe"

; Relative paths from script folder (tools\installer)
#ifndef MySourceDir
  #define MySourceDir "..\..\InvoiceDesk\bin\Release\net8.0-windows\win-x64\publish"
#endif
#define MyLicenseFile "..\..\LICENSE"

[Setup]
AppId={{6D828B35-29F8-4EF2-96F5-02C754C0C6D9}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={commonpf64}\InvoiceDesk
DefaultGroupName=InvoiceDesk
DisableDirPage=no
DisableProgramGroupPage=yes
LicenseFile={#MyLicenseFile}
OutputBaseFilename=InvoiceDesk-Setup
OutputDir=..\..\executable
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
PrivilegesRequired=admin
SetupLogging=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
LicenseLabel3=InvoiceDesk is licensed under the GNU General Public License, version 3 or (at your option) any later version. Please read the license below. You must accept its terms before continuing.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Additional shortcuts:"; Flags: unchecked

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#MyLicenseFile}"; DestDir: "{app}"; Flags: ignoreversion
#if FileExists("Payloads\windowsdesktop-runtime-8.0-win-x64.exe")
Source: "Payloads\windowsdesktop-runtime-8.0-win-x64.exe"; Flags: dontcopy
#endif
#if FileExists("Payloads\MicrosoftEdgeWebview2Setup.exe")
Source: "Payloads\MicrosoftEdgeWebview2Setup.exe"; Flags: dontcopy
#endif
#if FileExists("Payloads\SqlLocalDB.msi")
Source: "Payloads\SqlLocalDB.msi"; Flags: dontcopy
#endif

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{commondesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
function InitializeSetup(): Boolean;
var
  I: Integer;
  LicenseAccepted: Boolean;
begin
  LicenseAccepted := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/ACCEPTLICENSE') = 0 then
      LicenseAccepted := True;

  Result := not WizardSilent or LicenseAccepted;
  if not Result then
  begin
    Log('Silent setup requires explicit GPL-3.0-or-later acceptance via /ACCEPTLICENSE.');
    SuppressibleMsgBox('Silent setup requires acceptance of GPL version 3 or later. Review the license and pass /ACCEPTLICENSE to accept it.', mbError, MB_OK, IDOK);
  end;
end;

procedure InitializeWizard();
begin
  if not WizardSilent then
    WizardForm.LicenseNotAcceptedRadio.Checked := True;
end;

// --- Prerequisite Detection Functions ---

function DotNetDesktopRuntimeInstalled(): Boolean;
var
  Values: TArrayOfString;
  I: Integer;
begin
  Result := False;
  // Runtime versions are value names, not subkeys.
  if RegGetValueNames(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Values) then
  begin
    for I := 0 to GetArrayLength(Values) - 1 do
    begin
      if Pos('8.', Values[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
  if not Result and RegGetValueNames(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Values) then
  begin
    for I := 0 to GetArrayLength(Values) - 1 do
    begin
      if Pos('8.', Values[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function WebView2Installed(): Boolean;
var
  PvVersion: String;
begin
  Result := False;
  if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', PvVersion) or
     RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', PvVersion) then
  begin
    if (PvVersion <> '') and (PvVersion <> '0.0.0.0') then
      Result := True;
  end;
end;

function LocalDbInstalled(): Boolean;
var
  Versions: TArrayOfString;
  I, Dot: Integer;
begin
  Result := False;
  if RegGetSubkeyNames(HKLM64, 'SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions', Versions) then
    for I := 0 to GetArrayLength(Versions) - 1 do
    begin
      Dot := Pos('.', Versions[I]);
      if (Dot > 0) and (StrToIntDef(Copy(Versions[I], 1, Dot - 1), 0) >= 13) then
      begin
        Result := True;
        Exit;
      end;
    end;
end;

// --- Safe Prerequisite Helper ---

function SafeDownloadPrerequisite(const PrimaryUrl, FallbackUrl, TargetFilename: String): Boolean;
begin
  Result := True;
  try
    DownloadTemporaryFile(PrimaryUrl, TargetFilename, '', nil);
  except
    Log(Format('Primary download failed for %s (%s). Attempting fallback...', [TargetFilename, PrimaryUrl]));
    if FallbackUrl <> '' then
    begin
      try
        DownloadTemporaryFile(FallbackUrl, TargetFilename, '', nil);
      except
        Result := False;
      end;
    end
    else
      Result := False;
  end;
end;

// --- Automated Installation of Prerequisites ---

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  PayloadPath: String;
begin
  Result := '';

  // 1. Install .NET 8 Desktop Runtime (x64) if missing
  if not DotNetDesktopRuntimeInstalled() then
  begin
    WizardForm.StatusLabel.Caption := 'Installing .NET 8 Desktop Runtime...';
    PayloadPath := ExpandConstant('{src}\Payloads\windowsdesktop-runtime-8.0-win-x64.exe');
    if not FileExists(PayloadPath) then
    begin
      PayloadPath := ExpandConstant('{tmp}\windowsdesktop-runtime-8.0-win-x64.exe');
#if FileExists("Payloads\windowsdesktop-runtime-8.0-win-x64.exe")
      ExtractTemporaryFile('windowsdesktop-runtime-8.0-win-x64.exe');
#endif
      if not FileExists(PayloadPath) then
      begin
        if not SafeDownloadPrerequisite(
          'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe',
          'https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/8.0.30/windowsdesktop-runtime-8.0.30-win-x64.exe',
          'windowsdesktop-runtime-8.0-win-x64.exe') then
        begin
          Result := 'Failed to download .NET 8 Desktop Runtime. Please check your Internet connection and try again.';
          Exit;
        end;
      end;
    end;

    if Exec(PayloadPath, '/install /quiet /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    begin
      if ResultCode = 3010 then
      begin
        NeedsRestart := True;
        Result := 'Restart Windows to finish installing .NET 8 Desktop Runtime, then run setup again.';
        Exit;
      end;
      if ResultCode <> 0 then
      begin
        Result := Format('.NET 8 Desktop Runtime installation failed (code %d).', [ResultCode]);
        Exit;
      end;
    end
    else
    begin
      Result := 'Failed to execute .NET 8 Desktop Runtime installer.';
      Exit;
    end;
    if not DotNetDesktopRuntimeInstalled() then
    begin
      Result := '.NET 8 Desktop Runtime was not detected after installation.';
      Exit;
    end;
  end;

  // 2. Install Microsoft Edge WebView2 Runtime if missing
  if not WebView2Installed() then
  begin
    WizardForm.StatusLabel.Caption := 'Installing Microsoft Edge WebView2 Runtime...';
    PayloadPath := ExpandConstant('{src}\Payloads\MicrosoftEdgeWebview2Setup.exe');
    if not FileExists(PayloadPath) then
    begin
      PayloadPath := ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe');
#if FileExists("Payloads\MicrosoftEdgeWebview2Setup.exe")
      ExtractTemporaryFile('MicrosoftEdgeWebview2Setup.exe');
#endif
      if not FileExists(PayloadPath) then
      begin
        if not SafeDownloadPrerequisite(
          'https://go.microsoft.com/fwlink/p/?LinkId=2124703',
          'https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/cd85e594-6b6d-4efb-ae8c-3563a0a78bfc/MicrosoftEdgeWebview2Setup.exe',
          'MicrosoftEdgeWebview2Setup.exe') then
        begin
          Result := 'Failed to download Microsoft Edge WebView2 Runtime. Please check your Internet connection and try again.';
          Exit;
        end;
      end;
    end;

    if Exec(PayloadPath, '/silent /install', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
    begin
      if ResultCode = 3010 then
      begin
        NeedsRestart := True;
        Result := 'Restart Windows to finish installing WebView2, then run setup again.';
        Exit;
      end;
      if ResultCode <> 0 then
      begin
        Result := Format('WebView2 installation failed (code %d).', [ResultCode]);
        Exit;
      end;
    end
    else
    begin
      Result := 'Failed to execute WebView2 installer.';
      Exit;
    end;
    if not WebView2Installed() then
    begin
      Result := 'WebView2 Runtime was not detected after installation.';
      Exit;
    end;
  end;

  // 3. Install SQL Server LocalDB if missing
  if not LocalDbInstalled() then
  begin
    WizardForm.StatusLabel.Caption := 'Installing SQL Server LocalDB...';
    PayloadPath := ExpandConstant('{src}\Payloads\SqlLocalDB.msi');
    if not FileExists(PayloadPath) then
    begin
      PayloadPath := ExpandConstant('{tmp}\SqlLocalDB.msi');
#if FileExists("Payloads\SqlLocalDB.msi")
      ExtractTemporaryFile('SqlLocalDB.msi');
#endif
      if not FileExists(PayloadPath) then
      begin
        if not SafeDownloadPrerequisite(
          'https://download.microsoft.com/download/6/d/f/6df2ef5b-235c-4b38-89cb-d3d98797dbfc/SqlLocalDB.msi',
          'https://download.microsoft.com/download/3/8/d/38de7036-2433-4207-8eae-06e247e17b25/SqlLocalDB.msi',
          'SqlLocalDB.msi') then
        begin
          Result := 'Failed to download SQL Server LocalDB. Please check your Internet connection and try again.';
          Exit;
        end;
      end;
    end;

    if Exec('msiexec.exe', '/i "' + PayloadPath + '" IACCEPTSQLLOCALDBLICENSETERMS=YES /qn /norestart', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      if ResultCode = 3010 then
      begin
        NeedsRestart := True;
        Result := 'Restart Windows to finish installing SQL Server LocalDB, then run setup again.';
        Exit;
      end;
      if ResultCode <> 0 then
      begin
        Result := Format('SQL Server LocalDB installation failed (code %d).', [ResultCode]);
        Exit;
      end;
    end
    else
    begin
      Result := 'Failed to execute SQL Server LocalDB installer.';
      Exit;
    end;
    if not LocalDbInstalled() then
    begin
      Result := 'SQL Server LocalDB was not detected after installation.';
      Exit;
    end;
  end;
end;
