[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SetupX64,
    [Parameter(Mandatory)] [string] $SetupX86,
    [string] $LegacySetup,
    [string] $ProbeExecutable,
    [string] $ResultsRoot
)

# Run only in an administrator process on a disposable Windows acceptance target.
# The script refuses an installed product or connected receiver and restores the
# existing preference, service-data and Windows Time state. Keep the physical
# receiver disconnected throughout this test; no clock correction is requested.
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    if (-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'This acceptance test requires an administrator process.'
    }
    $viewerSid = $identity.User.Value
} finally { $identity.Dispose() }
if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
    throw 'Run the combined x64/x86 acceptance suite in native 64-bit Windows PowerShell.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class GpsSetupAcceptancePrivilege {
    [StructLayout(LayoutKind.Sequential)] struct Luid { public uint Low; public int High; }
    [StructLayout(LayoutKind.Sequential)] struct TokenPrivileges { public uint Count; public Luid Luid; public uint Attributes; }
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool LookupPrivilegeValue(string system,string name,out Luid luid);
    [DllImport("advapi32.dll",SetLastError=true)] static extern bool AdjustTokenPrivileges(IntPtr token,bool disable,ref TokenPrivileges privileges,uint size,IntPtr previous,IntPtr returned);
    public static void EnableRestore() {
        IntPtr token;
        if (!OpenProcessToken(GetCurrentProcess(),0x28,out token)) throw new Win32Exception();
        try {
            Luid luid;
            if (!LookupPrivilegeValue(null,"SeRestorePrivilege",out luid)) throw new Win32Exception();
            var privileges=new TokenPrivileges { Count=1,Luid=luid,Attributes=2 };
            if (!AdjustTokenPrivileges(token,false,ref privileges,0,IntPtr.Zero,IntPtr.Zero)) throw new Win32Exception();
            int error=Marshal.GetLastWin32Error();
            if (error!=0) throw new Win32Exception(error);
        } finally { CloseHandle(token); }
    }
}
'@
# Restoring the original service-owned runtime-cache owner requires this
# existing administrator privilege in this acceptance process only.
[GpsSetupAcceptancePrivilege]::EnableRestore()
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$SetupX64 = (Resolve-Path -LiteralPath $SetupX64).Path
$SetupX86 = (Resolve-Path -LiteralPath $SetupX86).Path
if (-not $ProbeExecutable) { $ProbeExecutable = Join-Path (Split-Path -Parent (Split-Path -Parent $SetupX64)) 'bin\win-x64\GPSControl.exe' }
$ProbeExecutable = (Resolve-Path -LiteralPath $ProbeExecutable).Path
if (-not $LegacySetup) { $LegacySetup = Join-Path $projectRoot 'export\GPSControl-2.0.3-win-x86-Setup.exe' }
$LegacySetup = (Resolve-Path -LiteralPath $LegacySetup).Path
$testId = [Guid]::NewGuid().ToString('N')
if (-not $ResultsRoot) { $ResultsRoot = Join-Path $projectRoot ".build-tools\integrated-setup-$testId" }
$ResultsRoot = [IO.Path]::GetFullPath($ResultsRoot)
if (Test-Path -LiteralPath $ResultsRoot) { throw 'Use a new, empty acceptance results path.' }
$applicationFolder = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) "GPS Control Setup Acceptance-$testId"
$serviceFolder = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'GPS Control Receiver'
$serviceData = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'GPS Control Receiver'
$desktopData = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GPS Control\2.0'
$legacyFolder = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\GPS Control 2.0'
$uninstallKey = 'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{A29EB72F-4D74-4D51-9119-4ED770E1CCB2}_is1'
$legacyKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PackageStudioPro_GPS Control'
$legacyKeyRelative = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\PackageStudioPro_GPS Control'
$timeParameters = 'HKLM:\SYSTEM\CurrentControlSet\Services\W32Time\Parameters'
$timeServiceKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\W32Time'
$commonShortcutPaths = @(
    (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'GPS Control 2.0.lnk'),
    (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'GPS Control 2.0.lnk')
)
$receiverObserved = $false
function Assert-NoGpsReceiver {
    $devices = @(Get-CimInstance Win32_PnPEntity -ErrorAction Stop | Where-Object {
        $_.PNPDeviceID -match 'VID_1546&PID_01A7' -and $_.ConfigManagerErrorCode -ne 45
    })
    if ($devices.Count) { $script:receiverObserved = $true; throw 'A VK-172 receiver is connected. Disconnect it before running clock-service installation tests.' }
}
Assert-NoGpsReceiver
if (Get-Service -Name GPSControlReceiver -ErrorAction SilentlyContinue) { throw 'An existing GPS Control service was preserved; use a clean test target.' }
function Test-LegacyRegistration {
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry32, [Microsoft.Win32.RegistryView]::Registry64)) {
        $hive = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, $view)
        try { $key = $hive.OpenSubKey($legacyKeyRelative); if ($null -ne $key) { $key.Dispose(); return $true } }
        finally { $hive.Dispose() }
    }
    return $false
}
if ((Test-Path -LiteralPath $uninstallKey) -or (Test-LegacyRegistration) -or (Test-Path -LiteralPath $legacyFolder)) {
    throw 'An existing GPS Control installation was preserved; use a clean test target.'
}
foreach ($shortcut in $commonShortcutPaths) { if (Test-Path -LiteralPath $shortcut) { throw "An existing shortcut was preserved: $shortcut" } }
if (Test-Path -LiteralPath $applicationFolder) { throw 'Unexpected preexisting acceptance application folder.' }
New-Item -Path $ResultsRoot -ItemType Directory | Out-Null
$checks = [Collections.Generic.List[object]]::new()
$snapshots = [Collections.Generic.List[object]]::new()
$suiteSucceeded = $false
$cleanupSucceeded = $false
$unsafeProcessOutstanding = $false
$originalClockRight = $null
$clockRightBaselineChanged = $false
$probe = Join-Path $ResultsRoot 'GPSControlProbe.exe'
$applicationExe = Join-Path $applicationFolder 'GPSControl.exe'
$priorTime = Get-ItemProperty -LiteralPath $timeParameters
$priorTypeExists = $null -ne $priorTime.PSObject.Properties['Type']
$priorType = if ($priorTypeExists) { $priorTime.Type } else { $null }
$priorTimeStart = (Get-ItemProperty -LiteralPath $timeServiceKey).Start
$priorTimeServiceConfiguration = Get-ItemProperty -LiteralPath $timeServiceKey
$priorTimeDelayedExists = $null -ne $priorTimeServiceConfiguration.PSObject.Properties['DelayedAutoStart']
$priorTimeDelayed = $priorTimeServiceConfiguration.DelayedAutoStart
$priorTimeRunning = (Get-Service -Name W32Time).Status -eq 'Running'
$timeObservations = [Collections.Generic.List[object]]::new()

function Assert-GpsSetup([bool] $Condition, [string] $Name) {
    if (-not $Condition) { throw "Acceptance check failed: $Name" }
    $checks.Add([ordered]@{ name = $Name; result = 'passed' })
    Write-Output "PASS: $Name"
}

function Invoke-TestProcess([string] $Executable, [string] $Arguments, [string] $Name, [int] $TimeoutSeconds = 240) {
    Write-Host "Running: $Name"
    $logName = $Name -replace '[^A-Za-z0-9_-]', '-'
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Executable
    $start.Arguments = $Arguments
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    $started = [DateTime]::UtcNow
    $stdout = $null
    $stderr = $null
    $exitCode = $null
    try {
        if (-not $process.Start()) { throw "The acceptance process did not start: $Name" }
        # Keep the native handle from the explicit Process.Start call. Windows
        # PowerShell 5 Start-Process can otherwise expose a null ExitCode for
        # a short-lived child even after WaitForExit returned successfully.
        $nativeHandle = $process.Handle
        $childId = $process.Id
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        $lastProgress = [DateTime]::UtcNow
        while (-not $process.WaitForExit(1000)) {
            if ([DateTime]::UtcNow -gt $deadline) {
                # Kill only this fixture-owned process tree before restoring
                # state. A live installer must never race the restoration.
                & (Join-Path $env:SystemRoot 'System32\taskkill.exe') /PID $process.Id /T /F | Out-Host
                if (-not $process.WaitForExit(10000)) {
                    $script:unsafeProcessOutstanding = $true
                    throw "The timed-out test process could not be stopped: $Name (PID $($process.Id)). State was preserved for inspection."
                }
                throw "The timed-out fixture-owned process tree was stopped: $Name (PID $($process.Id))."
            }
            if (([DateTime]::UtcNow - $lastProgress).TotalSeconds -ge 20) { Write-Host "Still running: $Name"; $lastProgress = [DateTime]::UtcNow }
        }
        $process.Refresh()
        if (-not $process.HasExited -or $null -eq $process.ExitCode) { throw "The child exit code is unavailable: $Name (PID $childId)" }
        $exitCode = [int]$process.ExitCode
        Write-Host "Exit code: $Name = $exitCode"
        return $exitCode
    }
    finally {
        $captureComplete = $true
        foreach ($capture in @(@($stdout, 'stdout'), @($stderr, 'stderr'))) {
            if ($null -ne $capture[0]) {
                if ($capture[0].Wait(10000)) {
                    [IO.File]::WriteAllText((Join-Path $ResultsRoot ($logName + '.' + $capture[1] + '.log')), $capture[0].GetAwaiter().GetResult())
                } else {
                    $captureComplete = $false
                    $script:unsafeProcessOutstanding = $true
                }
            }
        }
        [ordered]@{
            name = $Name; executable = $Executable; arguments = $Arguments;
            processId = $childId; exitCode = $exitCode; nativeHandleRetained = ($null -ne $nativeHandle);
            startedAtUtc = $started.ToString('o'); finishedAtUtc = [DateTime]::UtcNow.ToString('o'); outputCaptureComplete = $captureComplete
        } | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $ResultsRoot ($logName + '.process.json')) -Encoding utf8
        $process.Dispose()
        if (-not $captureComplete) { throw "The child output pipes did not close: $Name. State was preserved for inspection." }
    }
}

function Invoke-Setup([string] $Executable, [string] $Name) {
    Assert-NoGpsReceiver
    $log = Join-Path $ResultsRoot ($Name + '.log')
    $result = Invoke-TestProcess $Executable ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /DIR="' + $applicationFolder + '" /LOG="' + $log + '"') $Name
    Assert-GpsSetup ($result -eq 0) "$Name exits successfully"
}

function Invoke-Uninstall([string] $Name) {
    $result = Invoke-TestProcess (Join-Path $applicationFolder 'unins000.exe') ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="' + (Join-Path $ResultsRoot ($Name + '.log')) + '"') $Name
    Assert-GpsSetup ($result -eq 0) "$Name exits successfully"
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ((Test-Path -LiteralPath (Join-Path $applicationFolder 'unins000.exe')) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
    Assert-GpsSetup (-not (Get-Service -Name GPSControlReceiver -ErrorAction SilentlyContinue)) "$Name removes the service"
}

function Save-Tree([string] $Path, [string] $Name) {
    $snapshot = [ordered]@{ path = $Path; existed = (Test-Path -LiteralPath $Path); zip = (Join-Path $ResultsRoot ($Name + '.zip')); metadata = @() }
    if ($snapshot.existed) {
        $entries = @((Get-Item -LiteralPath $Path -Force)) + @(Get-ChildItem -LiteralPath $Path -Recurse -Force)
        foreach ($entry in $entries) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "A linked preexisting state path was preserved: $($entry.FullName)" }
            $snapshot.metadata += [ordered]@{ path = $entry.FullName; directory = $entry.PSIsContainer; attributes = [int]$entry.Attributes; modified = $entry.LastWriteTimeUtc; created = $entry.CreationTimeUtc; accessed = $entry.LastAccessTimeUtc; sddl = (Get-Acl -LiteralPath $entry.FullName).Sddl }
        }
        [IO.Compression.ZipFile]::CreateFromDirectory($Path, $snapshot.zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    }
    $snapshots.Add($snapshot)
}

function Restore-Tree($Snapshot) {
    $path = [IO.Path]::GetFullPath($Snapshot.path)
    if ($path -notin @($desktopData, $serviceData, $serviceFolder)) { throw 'Unexpected state restoration root.' }
    if (Test-Path -LiteralPath $path) {
        foreach ($entry in @((Get-Item -LiteralPath $path -Force)) + @(Get-ChildItem -LiteralPath $path -Recurse -Force)) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "A linked restoration target was preserved: $($entry.FullName)" }
        }
        # These three exact roots were snapshotted before this test modified them.
        Remove-Item -LiteralPath $path -Recurse -Force
    }
    if ($Snapshot.existed) {
        New-Item -Path $path -ItemType Directory -Force | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory($Snapshot.zip, $path)
        foreach ($entry in @($Snapshot.metadata | Sort-Object { $_.path.Length } -Descending)) {
            $acl = if ($entry.directory) { [Security.AccessControl.DirectorySecurity]::new() } else { [Security.AccessControl.FileSecurity]::new() }
            $acl.SetSecurityDescriptorSddlForm($entry.sddl)
            Set-Acl -LiteralPath $entry.path -AclObject $acl
            [IO.File]::SetAttributes($entry.path, [IO.FileAttributes]$entry.attributes)
            $restored = Get-Item -LiteralPath $entry.path -Force
            $restored.LastWriteTimeUtc = $entry.modified
            $restored.CreationTimeUtc = $entry.created
            $restored.LastAccessTimeUtc = $entry.accessed
        }
    }
}

function Assert-Service([string] $Architecture, [int] $Interval, [int] $Threshold) {
    Assert-NoGpsReceiver
    $service = Get-CimInstance Win32_Service -Filter "Name='GPSControlReceiver'"
    Assert-GpsSetup ($null -ne $service -and $service.State -eq 'Running') "$Architecture service is Running without a GPS receiver"
    Assert-GpsSetup ($service.StartMode -eq 'Auto') "$Architecture service starts automatically"
    Assert-GpsSetup ($service.StartName -eq 'NT SERVICE\GPSControlReceiver') "$Architecture service uses its dedicated account"
    Assert-GpsSetup ($service.PathName -match (' --service ' + [regex]::Escape($viewerSid) + '$')) "$Architecture service authorizes the installing account"
    $settings = Get-Content -LiteralPath (Join-Path $serviceData 'settings\monitor.json') -Raw | ConvertFrom-Json
    Assert-GpsSetup ($settings.SyncIntervalSeconds -eq $Interval -and $settings.DriftThresholdMilliseconds -eq $Threshold) "$Architecture service retains the selected timing"
    Assert-GpsSetup ((Invoke-TestProcess $applicationExe '--service-clock-right Check' ($Architecture + '-clock-right')) -eq 0) "$Architecture service account has clock-setting permission"
    Assert-GpsSetup ((Get-ItemProperty -LiteralPath $timeParameters).Type -eq 'NoSync') "$Architecture automatically selects GPS instead of network time"
    Assert-WindowsTimeConfiguration $Architecture
    $timeRuntime = Get-Service -Name W32Time
    if ($timeRuntime.Status -eq 'Running') {
        $queryName = $Architecture + '-windows-time-configuration'
        $queryResult = Invoke-TestProcess (Join-Path $env:SystemRoot 'System32\w32tm.exe') '/query /configuration' $queryName
        if ($queryResult -eq 0) {
            $queryLogName = $queryName -replace '[^A-Za-z0-9_-]', '-'
            $configuration = Get-Content -LiteralPath (Join-Path $ResultsRoot ($queryLogName + '.stdout.log')) -Raw
            Assert-GpsSetup ($configuration -match '\bNoSync\b') "$Architecture running Windows Time uses the effective NoSync configuration"
        } else {
            # A trigger-start service may stop between the status query and
            # w32tm. Its configured authority still governs the next start.
            $afterQuery = Get-Service -Name W32Time
            Assert-GpsSetup ($afterQuery.Status -ne 'Running') "$Architecture Windows Time configuration query ended after its idle stop"
        }
    }
}

function Assert-WindowsTimeConfiguration([string] $Phase) {
    $configuration = Get-ItemProperty -LiteralPath $timeServiceKey
    $hasDelayed = $null -ne $configuration.PSObject.Properties['DelayedAutoStart']
    $runtime = Get-Service -Name W32Time
    $timeObservations.Add([ordered]@{
        phase = $Phase; observedAtUtc = [DateTime]::UtcNow.ToString('o'); runtimeStatus = $runtime.Status.ToString();
        start = $configuration.Start; hasDelayedAutoStart = $hasDelayed; delayedAutoStart = $configuration.DelayedAutoStart;
        sourceType = (Get-ItemProperty -LiteralPath $timeParameters).Type
    })
    Assert-GpsSetup ($configuration.Start -eq $priorTimeStart -and $hasDelayed -eq $priorTimeDelayedExists -and
        (-not $priorTimeDelayedExists -or $configuration.DelayedAutoStart -eq $priorTimeDelayed)) "$Phase preserves Windows Time startup configuration"
}

function Assert-Payload([string] $Setup) {
    $manifest = Get-Content -LiteralPath ($Setup + '.manifest.json') -Raw | ConvertFrom-Json
    foreach ($file in $manifest.payload) {
        $installed = Join-Path $applicationFolder $file.file
        Assert-GpsSetup ((Test-Path -LiteralPath $installed) -and (Get-FileHash -LiteralPath $installed).Hash -eq $file.sha256) ("Installed payload matches: " + $file.file)
    }
}

function Install-LegacyFixture {
    # Package Studio's ZIP has a native setup prefix. Locate its bounded EOCD
    # and open the ZIP region explicitly rather than extracting arbitrary paths.
    $bytes = [IO.File]::ReadAllBytes($LegacySetup)
    $eocd = -1
    for ($index = $bytes.Length - 22; $index -ge [Math]::Max(0, $bytes.Length - 65557); $index--) {
        if ($bytes[$index] -eq 80 -and $bytes[$index + 1] -eq 75 -and $bytes[$index + 2] -eq 5 -and $bytes[$index + 3] -eq 6) { $eocd = $index; break }
    }
    if ($eocd -lt 0) { throw 'The known legacy installer ZIP was not found.' }
    $zipStart = $eocd - [BitConverter]::ToUInt32($bytes, $eocd + 12) - [BitConverter]::ToUInt32($bytes, $eocd + 16)
    if ($zipStart -lt 0) { throw 'Invalid legacy installer ZIP offset.' }
    $legacyStage = Join-Path $ResultsRoot 'legacy-package'
    New-Item -Path $legacyStage -ItemType Directory | Out-Null
    $stream = [IO.MemoryStream]::new($bytes, [int]$zipStart, [int]($bytes.Length - $zipStart), $false, $false)
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    try {
        foreach ($entry in $archive.Entries) {
            $target = [IO.Path]::GetFullPath((Join-Path $legacyStage $entry.FullName))
            if (-not $target.StartsWith($legacyStage + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Legacy package entry escaped the test stage.' }
            if ($entry.FullName.EndsWith('/')) { New-Item -Path $target -ItemType Directory -Force | Out-Null; continue }
            New-Item -Path (Split-Path -Parent $target) -ItemType Directory -Force | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
        }
    } finally { $archive.Dispose(); $stream.Dispose() }
    $legacyProject = Join-Path $legacyStage 'install.wiproj'
    $result = Invoke-TestProcess (Join-Path $legacyStage 'WipRuntime.exe') ('"' + $legacyProject + '" --install') 'legacy-2.0.3-install'
    Assert-GpsSetup ($result -eq 0 -and (Test-LegacyRegistration)) 'Actual 2.0.3 payload creates the per-user installation'
    Assert-GpsSetup (Test-Path -LiteralPath (Join-Path $legacyFolder 'GPSControl.exe')) 'Legacy application exists before migration'
    Set-Content -LiteralPath (Join-Path $legacyFolder 'acceptance-user-data.txt') -Value 'GPS Control acceptance preservation sentinel' -Encoding utf8
}

try {
    $originalClockRight = Invoke-TestProcess $ProbeExecutable '--service-clock-right Check' 'pretest-clock-right-check'
    if ($originalClockRight -eq 0) {
        $revokeResult = Invoke-TestProcess $ProbeExecutable '--service-clock-right Revoke' 'temporarily-clear-preexisting-clock-right'
        if ($revokeResult -ne 0) { throw "Could not prepare the existing clock right for this test (exit $revokeResult)." }
        $clockRightBaselineChanged = $true
    } elseif ($originalClockRight -ne 1314) {
        throw "The initial clock-right check returned unexpected Win32/LSA exit code $originalClockRight. No installation was started."
    }
    Save-Tree $desktopData 'pretest-desktop-state'
    Save-Tree $serviceData 'pretest-service-data'
    Save-Tree $serviceFolder 'pretest-service-files'
    $snapshots | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ResultsRoot 'state-snapshots.json') -Encoding utf8
    New-Item -Path $desktopData -ItemType Directory -Force | Out-Null
    $settings = [ordered]@{ SchemaVersion = 1; AutomaticPort = $true; Port = $null; DeviceId = $null; Baud = 9600; DisplayLocal = $false; SyncIntervalSeconds = 17; DriftThresholdMilliseconds = 3500 }
    $settings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $desktopData 'monitor.json') -Encoding utf8
    $sharedSettings = Join-Path $serviceData 'settings\monitor.json'
    if (Test-Path -LiteralPath $sharedSettings) { Remove-Item -LiteralPath $sharedSettings -Force }
    Invoke-Setup $SetupX64 'fresh-x64-install'
    Assert-Service 'fresh x64' 17 3500
    Assert-Payload $SetupX64
    Invoke-Uninstall 'fresh-x64-uninstall'
    Install-LegacyFixture
    Invoke-Setup $SetupX64 'upgrade-legacy-to-x64'
    Assert-Service 'x64' 17 3500
    Assert-Payload $SetupX64
    Assert-GpsSetup (-not (Test-LegacyRegistration)) 'Legacy uninstall registration is removed automatically'
    Assert-GpsSetup (-not (Test-Path -LiteralPath (Join-Path $legacyFolder 'GPSControl.exe'))) 'Legacy application is removed automatically'
    Assert-GpsSetup ((Get-Content -LiteralPath (Join-Path $legacyFolder 'acceptance-user-data.txt') -Raw).Trim() -eq 'GPS Control acceptance preservation sentinel') 'Legacy migration preserves unexpected user files'
    foreach ($shortcut in $commonShortcutPaths) { Assert-GpsSetup (Test-Path -LiteralPath $shortcut) ('Shortcut created: ' + [IO.Path]::GetFileName($shortcut)) }
    $shared = Get-Content -LiteralPath $sharedSettings -Raw | ConvertFrom-Json
    $shared.SyncIntervalSeconds = 23; $shared.DriftThresholdMilliseconds = 4500
    $shared | ConvertTo-Json | Set-Content -LiteralPath $sharedSettings -Encoding utf8
    Set-Content -LiteralPath (Join-Path $applicationFolder 'docs\pdf\GPS-Control-2.0.4-Quick-Start-Guide.pdf') -Value 'repair-test-damage' -Encoding utf8
    Invoke-Setup $SetupX64 'repair-x64'
    Assert-Service 'x64 repair' 23 4500
    Assert-Payload $SetupX64
    # Test the service upgrade transaction after GPS already owns Windows Time.
    # A locked protected copy forces replacement to fail after Configure, so
    # rollback must restore the immediate pre-call authority, not an older one.
    $rollbackContext = Join-Path $ResultsRoot 'rollback-viewer.json'
    Assert-GpsSetup ((Invoke-TestProcess $applicationExe ('--installer-context "' + $rollbackContext + '"') 'rollback-context') -eq 0) 'Rollback test captures the installing account'
    $protectedExe = Join-Path $serviceFolder 'GPSControl.exe'
    $beforeFailureHash = (Get-FileHash -LiteralPath $protectedExe).Hash
    New-ItemProperty -LiteralPath $timeParameters -Name Type -Value 'AllSync' -PropertyType String -Force | Out-Null
    $protectedLock = [IO.File]::Open($protectedExe, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $failureResult = Invoke-TestProcess $applicationExe ('--installer-service Install "' + $rollbackContext + '"') 'injected-service-upgrade-failure'
        Assert-GpsSetup ($failureResult -ne 0) 'Locked protected executable causes a reported upgrade failure'
        Assert-GpsSetup ((Get-ItemProperty -LiteralPath $timeParameters).Type -eq 'AllSync') 'Failed upgrade restores the immediate pre-call time authority'
        Assert-GpsSetup ((Get-FileHash -LiteralPath $protectedExe).Hash -eq $beforeFailureHash) 'Failed upgrade preserves the original protected executable'
        Assert-GpsSetup ((Get-Service -Name GPSControlReceiver).Status -eq 'Running') 'Failed upgrade restarts the prior service'
        $afterFailureTiming = Get-Content -LiteralPath $sharedSettings -Raw | ConvertFrom-Json
        Assert-GpsSetup ($afterFailureTiming.SyncIntervalSeconds -eq 23 -and $afterFailureTiming.DriftThresholdMilliseconds -eq 4500) 'Failed upgrade preserves saved service timing'
    } finally { $protectedLock.Dispose() }
    Invoke-Setup $SetupX64 'repair-after-failed-upgrade'
    Assert-Service 'x64 failure recovery' 23 4500
    $runningDesktop = Start-Process -FilePath $applicationExe -WindowStyle Hidden -PassThru
    try {
        Assert-GpsSetup ($runningDesktop.WaitForInputIdle(15000) -and -not $runningDesktop.HasExited) 'A running x64 desktop exists before the x86 upgrade'
        Invoke-Setup $SetupX86 'cross-architecture-x86-upgrade'
        Assert-GpsSetup ($runningDesktop.WaitForExit(15000)) 'The x86 installer closes the existing x64 desktop automatically'
    } finally {
        if (-not $runningDesktop.HasExited) { $runningDesktop.CloseMainWindow() | Out-Null }
        $runningDesktop.Dispose()
    }
    Assert-Service 'x86 upgrade' 23 4500
    Assert-Payload $SetupX86
    Assert-NoGpsReceiver
    Stop-Service -Name GPSControlReceiver
    Start-Service -Name GPSControlReceiver
    Assert-Service 'x86 service restart' 23 4500
    # A missing account right makes the service fail closed. Rerunning Setup
    # must restore it and restart synchronization without a manual command.
    Stop-Service -Name GPSControlReceiver
    Assert-GpsSetup ((Invoke-TestProcess $applicationExe '--service-clock-right Revoke' 'inject-missing-clock-right') -eq 0) 'Clock-right failure fixture is prepared'
    Invoke-Setup $SetupX86 'repair-missing-clock-permission'
    Assert-Service 'x86 permission repair' 23 4500
    Copy-Item -LiteralPath $applicationExe -Destination $probe
    Invoke-Uninstall 'uninstall'
    Assert-GpsSetup ((Invoke-TestProcess $probe '--service-clock-right Check' 'clock-right-after-uninstall') -eq 1314) 'Uninstaller revokes the dedicated clock-setting right'
    Assert-GpsSetup (-not (Test-Path -LiteralPath $uninstallKey)) 'Only one product registration existed and is now removed'
    foreach ($shortcut in $commonShortcutPaths) { Assert-GpsSetup (-not (Test-Path -LiteralPath $shortcut)) ('Uninstaller removes shortcut: ' + [IO.Path]::GetFileName($shortcut)) }
    $afterTime = Get-ItemProperty -LiteralPath $timeParameters
    Assert-GpsSetup (($null -ne $afterTime.PSObject.Properties['Type']) -eq $priorTypeExists -and
        (-not $priorTypeExists -or $afterTime.Type -eq $priorType)) 'Uninstaller restores the previous Windows Time authority'
    Assert-WindowsTimeConfiguration 'Uninstaller'
    # A genuinely fresh x86 installation must use the documented defaults.
    if (Test-Path -LiteralPath $sharedSettings) { Remove-Item -LiteralPath $sharedSettings -Force }
    $desktopPreferences = Join-Path $desktopData 'monitor.json'
    if (Test-Path -LiteralPath $desktopPreferences) { Remove-Item -LiteralPath $desktopPreferences -Force }
    Invoke-Setup $SetupX86 'fresh-x86-defaults'
    Assert-Service 'fresh x86' 60 2000
    Assert-Payload $SetupX86
    Invoke-Uninstall 'fresh-x86-uninstall'
    Assert-GpsSetup ((Invoke-TestProcess $probe '--service-clock-right Check' 'fresh-x86-clock-right-after-uninstall') -eq 1314) 'Fresh x86 uninstallation revokes its clock-setting right'
    Assert-GpsSetup (((Get-ItemProperty -LiteralPath $timeParameters).Type) -eq $priorType) 'Fresh x86 uninstallation restores the previous time authority'
    Assert-WindowsTimeConfiguration 'Fresh x86 uninstaller'
    $suiteSucceeded = $true
}
finally {
    try {
        if ($unsafeProcessOutstanding) { throw 'An installer process may still be running. Restoration was deliberately skipped; state snapshots and logs were preserved.' }
        if (Test-Path -LiteralPath $applicationExe) {
            $result = Invoke-TestProcess $applicationExe '--installer-service Remove' 'final-service-cleanup'
            if ($result -ne 0) { throw 'The temporary service could not be removed safely.' }
        }
        if (Get-Service -Name GPSControlReceiver -ErrorAction SilentlyContinue) { throw 'Temporary service remains; state was preserved for inspection.' }
        $uninstaller = Join-Path $applicationFolder 'unins000.exe'
        if (Test-Path -LiteralPath $uninstaller) { $null = Invoke-TestProcess $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' 'final-uninstall-cleanup' }
        if ($clockRightBaselineChanged) {
            $restoreRight = Invoke-TestProcess $ProbeExecutable '--service-clock-right Grant' 'restore-preexisting-clock-right'
            if ($restoreRight -ne 0) { throw "The original clock right could not be restored (exit $restoreRight)." }
        }
        if ($null -ne $originalClockRight) {
            $restoredRight = Invoke-TestProcess $ProbeExecutable '--service-clock-right Check' 'verify-original-clock-right'
            if ($restoredRight -ne $originalClockRight) { throw "The original clock-right state was not restored (expected $originalClockRight, got $restoredRight)." }
        }
        if (Test-LegacyRegistration) {
            $legacyStage = Join-Path $ResultsRoot 'legacy-package'
            $legacyRuntime = Join-Path $legacyStage 'WipRuntime.exe'
            if (-not (Test-Path -LiteralPath $legacyRuntime)) { throw 'Legacy fixture cleanup runtime is unavailable; its files were preserved.' }
            $result = Invoke-TestProcess $legacyRuntime ('"' + (Join-Path $legacyStage 'install.wiproj') + '" --uninstall') 'final-legacy-fixture-cleanup'
            if ($result -ne 0 -or (Test-LegacyRegistration)) { throw 'The temporary legacy fixture could not be removed.' }
        }
        $sentinel = Join-Path $legacyFolder 'acceptance-user-data.txt'
        if ((Test-Path -LiteralPath $sentinel) -and (Get-Content -LiteralPath $sentinel -Raw).Trim() -eq 'GPS Control acceptance preservation sentinel') { Remove-Item -LiteralPath $sentinel -Force }
        if ((Test-Path -LiteralPath $legacyFolder) -and @(Get-ChildItem -LiteralPath $legacyFolder -Force).Count -eq 0) { Remove-Item -LiteralPath $legacyFolder }
        foreach ($snapshot in $snapshots) { Restore-Tree $snapshot }
        if ($priorTypeExists) { New-ItemProperty -LiteralPath $timeParameters -Name Type -Value $priorType -PropertyType String -Force | Out-Null }
        else { Remove-ItemProperty -LiteralPath $timeParameters -Name Type -ErrorAction SilentlyContinue }
        New-ItemProperty -LiteralPath $timeServiceKey -Name Start -Value $priorTimeStart -PropertyType DWord -Force | Out-Null
        if ($null -ne $priorTimeDelayed) { New-ItemProperty -LiteralPath $timeServiceKey -Name DelayedAutoStart -Value $priorTimeDelayed -PropertyType DWord -Force | Out-Null }
        elseif (-not $priorTimeDelayedExists) { Remove-ItemProperty -LiteralPath $timeServiceKey -Name DelayedAutoStart -ErrorAction SilentlyContinue }
        if ($priorTimeRunning) { Start-Service -Name W32Time } else { Stop-Service -Name W32Time -ErrorAction SilentlyContinue }
        $cleanupSucceeded = $true
    }
    finally {
        [ordered]@{
            version = '2.0.4'; success = $suiteSucceeded; cleanupSucceeded = $cleanupSucceeded; checks = $checks;
            actualOperatingSystemReboot = $false; serviceRestartTested = $suiteSucceeded; physicalReceiverDetected = $receiverObserved;
            windowsTimeStateRestored = $cleanupSucceeded; sourcePreferenceStateRestored = $cleanupSucceeded;
            originalClockRightExitCode = $originalClockRight; clockRightBaselineRestored = $cleanupSucceeded;
            windowsTimeRuntimeObservations = $timeObservations;
            windowsTimeRuntimeNote = 'Windows may start or idle-stop its trigger-start Windows Time service. Product acceptance verifies its unchanged startup configuration and the selected time authority; runtime status is recorded without forcing it while GPS is active.'
        } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $ResultsRoot 'results.json') -Encoding utf8
        Write-Output ('Acceptance results: ' + (Join-Path $ResultsRoot 'results.json'))
    }
}
if (-not $suiteSucceeded -or -not $cleanupSucceeded) { throw 'Integrated setup acceptance did not complete successfully.' }
