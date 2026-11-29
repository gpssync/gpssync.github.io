; One setup owns the application, clock permission and service lifecycle.
; Both architectures use one uninstall registry view and application ID.
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef AppRuntime
  #error AppRuntime is required
#endif
#ifndef SourceDir
  #error SourceDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
#ifndef AppIcon
  #error AppIcon is required
#endif

[Setup]
AppId={{A29EB72F-4D74-4D51-9119-4ED770E1CCB2}
AppName=GPS Control V2
AppVersion={#AppVersion}
AppPublisher=GPS Control
AppPublisherURL=https://gpssync.github.io/
AppSupportURL=https://gpssync.github.io/
AppUpdatesURL=https://gpssync.github.io/download.html
DefaultDirName={code:DefaultApplicationFolder}
DisableDirPage=yes
DefaultGroupName=GPS Control V2
DisableProgramGroupPage=yes
LicenseFile={#SourceDir}\EULA.txt
OutputDir={#OutputDir}
OutputBaseFilename=GPSControl-{#AppVersion}-{#AppRuntime}-Setup
SetupIconFile={#AppIcon}
UninstallDisplayIcon={app}\GPSControl.exe
PrivilegesRequired=admin
MinVersion=10.0
#if AppRuntime == "win-x64"
ArchitecturesAllowed=x64compatible
#else
ArchitecturesAllowed=x86compatible
#endif
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
UninstallLogging=yes
DisableReadyPage=yes

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce

[Dirs]
Name: "{tmp}\gps-control-context"; Permissions: users-modify; Flags: deleteafterinstall uninsneveruninstall

[Files]
Source: "{#SourceDir}\GPSControl.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\GPSControl.exe"; DestName: "GPSControl-setup.exe"; Flags: dontcopy
Source: "{#SourceDir}\EULA.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourceDir}\docs\guides\*"; DestDir: "{app}\docs\guides"; Flags: ignoreversion
Source: "{#SourceDir}\docs\pdf\*"; DestDir: "{app}\docs\pdf"; Flags: ignoreversion
Source: "{#SourceDir}\docs\licenses\*"; DestDir: "{app}\docs\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\GPS Control 2.0"; Filename: "{app}\GPSControl.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\GPS Control 2.0"; Filename: "{app}\GPSControl.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\GPSControl.exe"; Description: "Open GPS Control"; Flags: postinstall nowait skipifsilent runasoriginaluser

[Code]
var
  ServicePrepared: Boolean;
  ServiceInstalled: Boolean;
  SetupHelper: String;
  ServiceDiagnostic: String;

function DefaultApplicationFolder(Param: String): String;
begin
  if IsWin64 then
    Result := ExpandConstant('{commonpf64}\GPS Control 2.0')
  else
    Result := ExpandConstant('{commonpf32}\GPS Control 2.0');
end;

procedure LogServiceOutput(const Line: String; const Error, FirstLine: Boolean);
begin
  Log(Line);
  if not Error and (Trim(Line) <> '') then
  begin
    if Length(ServiceDiagnostic) > 3000 then ServiceDiagnostic := '';
    ServiceDiagnostic := ServiceDiagnostic + Line + #13#10;
  end;
end;

function RunServiceCommand(const Filename, Parameters: String): Boolean;
var
  ResultCode: Integer;
begin
  ResultCode := -1;
  ServiceDiagnostic := '';
  try
    Result := ExecAndLogOutput(Filename, Parameters, '', SW_HIDE, ewWaitUntilTerminated, ResultCode, @LogServiceOutput);
  except
    ServiceDiagnostic := GetExceptionMessage;
    Result := False;
  end;
  if Result then Result := ResultCode = 0;
  if not Result then
  begin
    if ServiceDiagnostic = '' then ServiceDiagnostic := Format('Windows returned error %d.', [ResultCode]);
    Log(Format('GPS Control service command failed (%d): %s', [ResultCode, Parameters]));
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if ServicePrepared then Exit;
  ExtractTemporaryFile('GPSControl-setup.exe');
  SetupHelper := ExpandConstant('{tmp}\GPSControl-setup.exe');
  if not RunServiceCommand(SetupHelper, '--installer-service Prepare') then
    Result := 'GPS Control could not prepare its service for installation. Setup has not replaced the application.' + #13#10 + ServiceDiagnostic
  else
    ServicePrepared := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ContextFile: String;
  ApplicationFile: String;
  ResultCode: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    ApplicationFile := ExpandConstant('{app}\GPSControl.exe');
    ContextFile := ExpandConstant('{tmp}\gps-control-context\viewer.json');
    WizardForm.StatusLabel.Caption := 'Preparing your GPS Control account...';
    if not ExecAsOriginalUser(ApplicationFile, '--installer-context ' + AddQuotes(ContextFile), '',
      SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('GPS Control could not identify the account that started Setup. The service was not installed.');
    if ResultCode <> 0 then
      RaiseException('GPS Control could not prepare your account. The service was not installed.');
    WizardForm.StatusLabel.Caption := 'Installing and starting GPS Control Receiver...';
    if not RunServiceCommand(ApplicationFile, '--installer-service Install ' + AddQuotes(ContextFile)) then
      RaiseException('GPS Control Receiver could not be installed and started. Setup did not complete successfully.' + #13#10 + ServiceDiagnostic);
    ServiceInstalled := True;
    WizardForm.StatusLabel.Caption := 'Completing the upgrade...';
    if not ExecAsOriginalUser(ApplicationFile, '--installer-legacy-cleanup ' + AddQuotes(ContextFile), '',
      SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      RaiseException('The service is running, but Setup could not complete the previous-version cleanup. Run this installer again to finish.');
    if ResultCode <> 0 then
      RaiseException('The service is running, but previous-version cleanup did not complete. Run this installer again to finish.');
    DeleteFile(ContextFile);
    WizardForm.StatusLabel.Caption := 'GPS Control Receiver is running. GPS synchronization will begin when qualified satellite time is available.';
  end;
end;

procedure DeinitializeSetup;
begin
  if ServicePrepared and not ServiceInstalled and FileExists(SetupHelper) then
    RunServiceCommand(SetupHelper, '--installer-service Resume');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ApplicationFile: String;
  ProtectedFile: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  ApplicationFile := ExpandConstant('{app}\GPSControl.exe');
  if not FileExists(ApplicationFile) then
  begin
    if IsWin64 then
      ProtectedFile := ExpandConstant('{commonpf64}\GPS Control Receiver\GPSControl.exe')
    else
      ProtectedFile := ExpandConstant('{commonpf32}\GPS Control Receiver\GPSControl.exe');
    if FileExists(ProtectedFile) then
    begin
      { Run a private copy so Remove can delete the protected service EXE. }
      if not ForceDirectories(ExpandConstant('{tmp}\gps-control-remove')) then
        RaiseException('GPS Control could not create its temporary removal workspace.');
      ApplicationFile := ExpandConstant('{tmp}\gps-control-remove\GPSControl.exe');
      if not FileCopy(ProtectedFile, ApplicationFile, True) then
        RaiseException('GPS Control could not prepare its service-removal application.');
    end;
  end;
  if not FileExists(ApplicationFile) then
    RaiseException('The GPS Control installation is damaged. Run the current installer to repair it before uninstalling.');
  if not RunServiceCommand(ApplicationFile, '--installer-service Remove') then
    RaiseException('GPS Control could not safely remove its service and clock permission. Uninstallation has stopped.' + #13#10 + ServiceDiagnostic);
end;
