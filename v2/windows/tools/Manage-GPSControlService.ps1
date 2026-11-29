[CmdletBinding()]
param(
    [ValidateSet('Status', 'Install', 'Start', 'Stop', 'Remove', 'Prepare', 'Resume')]
    [string] $Action = 'Status',
    [string] $Executable = (Join-Path $PSScriptRoot 'GPSControl.exe'),
    [ValidateSet('Automatic', 'Manual')]
    [string] $StartupType = 'Automatic',
    [int] $LauncherProcessId = 0,
    [string] $ViewerSid,
    [string] $PreferencesPath,
    [switch] $Installer
)

$ErrorActionPreference = 'Stop'
if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) {
    throw 'Run this script in 64-bit PowerShell on 64-bit Windows.'
}
$serviceName = 'GPSControlReceiver'
$serviceAccount = 'NT SERVICE\GPSControlReceiver'
$serviceSid = 'S-1-5-80-3061692026-2542407225-4291561901-669370514-3306473943'
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$serviceFolder = Join-Path $programFiles 'GPS Control Receiver'
$serviceExe = Join-Path $serviceFolder 'GPSControl.exe'
$auditFolder = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'GPS Control Receiver'
$settingsFolder = Join-Path $auditFolder 'settings'
$serviceSettings = Join-Path $settingsFolder 'monitor.json'
if ($Action -eq 'Status') {
    $service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
    if ($service) { $service | Select-Object Name, DisplayName, Status, StartType }
    else { 'GPS Control Receiver is not installed.' }
    return
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Open Windows PowerShell as administrator for changes to the GPS Control service.'
    }
    $subscriberSid = $identity.User.Value
}
finally { $identity.Dispose() }

function Invoke-GpsServiceController {
    param([string] $Arguments)
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path ([Environment]::SystemDirectory) 'sc.exe'))
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.Arguments = $Arguments
    $process = [Diagnostics.Process]::Start($start)
    try {
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Windows Service Control returned $($process.ExitCode)." }
    }
    finally { $process.Dispose() }
}

function Invoke-GpsClockPermission {
    param([string] $Operation, [string] $Path)
    $process = Start-Process -FilePath $Path -ArgumentList @('--service-clock-right', $Operation) -Wait -PassThru -WindowStyle Hidden
    try { if ($process.ExitCode -ne 0) { throw "Clock permission $Operation failed ($($process.ExitCode))." } }
    finally { $process.Dispose() }
}

function Stop-GpsExistingService {
    param($Existing)
    if (-not $Existing) { return }
    $process=if ($Existing.ProcessId -gt 0) { Get-Process -Id $Existing.ProcessId -ErrorAction SilentlyContinue }
    $controller=Get-Service -Name $serviceName
    try {
        if ($controller.Status -ne 'Stopped') { $controller.Stop() }
        $controller.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped,[TimeSpan]::FromSeconds(30))
        if ($process -and -not $process.WaitForExit(20000)) { throw 'The GPS Control service could not finish closing.' }
    }
    finally { $controller.Dispose(); if ($process) { $process.Dispose() } }
}
function Read-GpsTiming {
    param([string] $Path,[switch] $Recover)
    if (-not (Test-Path -LiteralPath $Path)) { return [pscustomobject]@{ Timing=$null; Invalid=$false } }
    $item=Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or $item.Length -gt 16384 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Saved timing settings are not a regular bounded file. Setup preserved the unexpected path.'
    }
    try {
        $seed=Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
        if ($seed.SchemaVersion -ne 1) { throw 'Saved settings use an unsupported schema.' }
        $result=[ordered]@{ SchemaVersion=1; AutomaticPort=$true; Port=$null; DeviceId=$null; Baud=9600;
            DisplayLocal=$false; SyncIntervalSeconds=60; DriftThresholdMilliseconds=2000 }
        foreach ($key in 'SyncIntervalSeconds','DriftThresholdMilliseconds') {
            if ($null -ne $seed.PSObject.Properties[$key]) {
                $value=$seed.$key
                $minimum=if ($key -eq 'SyncIntervalSeconds') { 1 } else { 100 }
                $maximum=if ($key -eq 'SyncIntervalSeconds') { 86400 } else { 60000 }
                if (($value -isnot [int] -and $value -isnot [long]) -or $value -lt $minimum -or $value -gt $maximum) { throw "Saved $key is invalid." }
                $result[$key]=$value
            }
        }
        return [pscustomobject]@{ Timing=$result; Invalid=$false }
    }
    catch {
        if (-not $Recover) { throw }
        Write-Warning ('Setup is recovering invalid saved timing: '+$_.Exception.Message)
        return [pscustomobject]@{ Timing=$null; Invalid=$true }
    }
}
$existing=Get-CimInstance Win32_Service -Filter "Name = '$serviceName'"
$expectedImage='^"'+[regex]::Escape($serviceExe)+'" --service (?<Viewer>S-[0-9]+(?:-[0-9]+)+)$'
if ($existing -and ($existing.PathName -notmatch $expectedImage -or $existing.StartName -notin @($serviceAccount,'NT AUTHORITY\LocalService'))) {
    throw 'The registered service does not match the GPS Control executable and account. It was preserved.'
}
$serviceRegistry='HKLM:\SYSTEM\CurrentControlSet\Services\'+$serviceName
if ($Action -eq 'Prepare') {
    if (-not $Installer) { throw 'Prepare is reserved for the integrated installer.' }
    foreach ($folder in @($serviceFolder,$auditFolder,$settingsFolder)) {
        if (Test-Path -LiteralPath $folder) {
            $item=Get-Item -LiteralPath $folder -Force
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw 'An unexpected linked service storage path was preserved.'
            }
        }
    }
    if (Test-Path -LiteralPath $serviceExe) {
        $item=Get-Item -LiteralPath $serviceExe -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $item.VersionInfo.ProductName -ne 'GPS Control' -or $item.VersionInfo.ProductVersion -notmatch '^\d+\.\d+\.\d+$' -or
            [version]$item.VersionInfo.ProductVersion -lt [version]'2.0.1') {
            throw 'An unexpected protected service executable was preserved.'
        }
    }
    if ($existing) {
        if ($null -eq (Get-ItemProperty -LiteralPath $serviceRegistry -Name SetupWasRunning -ErrorAction SilentlyContinue)) {
            $wasRunning=if ($existing.State -eq 'Running') { 1 } else { 0 }
            New-ItemProperty -LiteralPath $serviceRegistry -Name SetupWasRunning -PropertyType DWord -Value $wasRunning -Force | Out-Null
        }
        Stop-GpsExistingService $existing
    }
    'GPS Control is ready for setup.'
    return
}
if ($Action -eq 'Resume') {
    if (-not $Installer) { throw 'Resume is reserved for the integrated installer.' }
    if ($existing) {
        $state=Get-ItemProperty -LiteralPath $serviceRegistry -Name SetupWasRunning -ErrorAction SilentlyContinue
        if ($state -and $state.SetupWasRunning -eq 1) {
            Start-Service -Name $serviceName
            $controller=Get-Service -Name $serviceName
            try { $controller.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(30)) }
            finally { $controller.Dispose() }
        }
        Remove-ItemProperty -LiteralPath $serviceRegistry -Name SetupWasRunning -ErrorAction SilentlyContinue
    }
    'Previous GPS Control service state restored.'
    return
}
if ($Action -eq 'Install') {
    if ($existing -and -not $Installer) { throw 'GPS Control Receiver already exists. Remove the existing service before reinstalling.' }
    if ((Test-Path -LiteralPath $serviceFolder) -and -not $Installer) { throw "The service folder already exists: $serviceFolder" }
    if (Get-Process -Name GPSControl,GPSTimeSync -ErrorAction SilentlyContinue | Where-Object {
        $_.Id -ne $LauncherProcessId -and (-not $existing -or $_.Id -ne $existing.ProcessId)
    }) { throw 'GPS Control could not finish closing before service installation.' }
    $source=Get-Item -LiteralPath $Executable -Force
    if ($source.PSIsContainer -or ($source.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $source.Name -ne 'GPSControl.exe' -or $source.VersionInfo.ProductName -ne 'GPS Control' -or
        $source.VersionInfo.ProductVersion -notmatch '^\d+\.\d+\.\d+$' -or [version]$source.VersionInfo.ProductVersion -lt [version]'2.0.1') { throw 'Choose the GPSControl.exe from this release.' }
    if ($ViewerSid) {
        $viewer=[Security.Principal.SecurityIdentifier]::new($ViewerSid)
        if ($viewer.Value -ne $ViewerSid -or $ViewerSid -in @('S-1-5-18','S-1-5-19','S-1-5-20')) { throw 'The desktop viewer identity is invalid.' }
        $subscriberSid=$viewer.Value
    }
    elseif ($existing) { [void]($existing.PathName -match $expectedImage); $subscriberSid=$Matches.Viewer }
    $shared=Read-GpsTiming -Path $serviceSettings -Recover:$Installer
    $timing=$shared.Timing
    if (-not $timing) {
        $seedPath=if ($PreferencesPath) { [IO.Path]::GetFullPath($PreferencesPath) } else { Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'GPS Control\2.0\monitor.json' }
        $desktop=Read-GpsTiming -Path $seedPath -Recover:$Installer
        $timing=$desktop.Timing
    }
    if (-not $timing) { $timing=[ordered]@{ SchemaVersion=1; AutomaticPort=$true; Port=$null; DeviceId=$null; Baud=9600; DisplayLocal=$false; SyncIntervalSeconds=60; DriftThresholdMilliseconds=2000 } }
    $previousAcls=@{}
    foreach ($folder in @($serviceFolder,$auditFolder,$settingsFolder)) {
        if (Test-Path -LiteralPath $folder) {
            $item=Get-Item -LiteralPath $folder -Force
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'An unexpected linked service storage path was preserved.' }
            $previousAcls[$folder]=Get-Acl -LiteralPath $folder
        }
    }
    $previousCopy=$null
    $originalMoved=$false
    $originalCopyExisted=Test-Path -LiteralPath $serviceExe
    if ($originalCopyExisted) {
        $item=Get-Item -LiteralPath $serviceExe -Force
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.VersionInfo.ProductName -ne 'GPS Control') { throw 'An unexpected protected service executable was preserved.' }
    }
    $originalSettings=if (Test-Path -LiteralPath $serviceSettings) { ,[IO.File]::ReadAllBytes($serviceSettings) } else { $null }
    $originalRegistry=if ($existing) { Get-ItemProperty -LiteralPath $serviceRegistry } else { $null }
    $originallyRunning=$existing -and ($existing.State -eq 'Running' -or ($originalRegistry -and $originalRegistry.SetupWasRunning -eq 1))
    $registered=$false; $changedExisting=$false
    try {
        Stop-GpsExistingService $existing
        if (-not (Test-Path -LiteralPath $serviceFolder)) { New-Item -Path $serviceFolder -ItemType Directory | Out-Null }
        if ($originalCopyExisted) {
            $previousCopy=Join-Path $serviceFolder ('GPSControl.previous-'+[Guid]::NewGuid().ToString('N')+'.exe')
            Move-Item -LiteralPath $serviceExe -Destination $previousCopy
            $originalMoved=$true
        }
        Copy-Item -LiteralPath $source.FullName -Destination $serviceExe
        $imagePath='"{0}" --service {1}' -f $serviceExe,$subscriberSid
        $startType=if ($StartupType -eq 'Automatic') { 'auto' } else { 'demand' }
        $verb=if ($existing) { 'config' } else { 'create' }
        $scArguments='{0} {1} binPath= "{2}" start= {3} obj= "{4}" DisplayName= "GPS Control Receiver"' -f $verb,$serviceName,$imagePath.Replace('"','\"'),$startType,$serviceAccount
        Invoke-GpsServiceController -Arguments $scArguments
        if ($existing) { $changedExisting=$true } else { $registered=$true }
        Invoke-GpsServiceController -Arguments "privs $serviceName SeChangeNotifyPrivilege/SeSystemtimePrivilege"
        Invoke-GpsClockPermission -Operation Grant -Path $serviceExe
        $folderAcl=Get-Acl -LiteralPath $serviceFolder
        $folderAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($serviceSid),'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
        Set-Acl -LiteralPath $serviceFolder -AclObject $folderAcl
        if (-not (Test-Path -LiteralPath $auditFolder)) { New-Item -Path $auditFolder -ItemType Directory | Out-Null }
        $auditAcl=[Security.AccessControl.DirectorySecurity]::new(); $auditAcl.SetAccessRuleProtection($true,$false)
        $admins=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'); $auditAcl.SetOwner($admins)
        foreach ($sidText in @('S-1-5-18','S-1-5-32-544')) { $auditAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sidText),'FullControl','ContainerInherit,ObjectInherit','None','Allow')) }
        $auditAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($serviceSid),'Modify','ContainerInherit,ObjectInherit','None','Allow'))
        $auditAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($subscriberSid),'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
        Set-Acl -LiteralPath $auditFolder -AclObject $auditAcl
        if (-not (Test-Path -LiteralPath $settingsFolder)) { New-Item -Path $settingsFolder -ItemType Directory | Out-Null }
        $settingsAcl=[Security.AccessControl.DirectorySecurity]::new(); $settingsAcl.SetAccessRuleProtection($true,$false); $settingsAcl.SetOwner($admins)
        foreach ($sidText in @('S-1-5-18','S-1-5-32-544')) { $settingsAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sidText),'FullControl','ContainerInherit,ObjectInherit','None','Allow')) }
        $settingsAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($serviceSid),'ReadAndExecute','ContainerInherit,ObjectInherit','None','Allow'))
        $settingsAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($subscriberSid),'Modify','ContainerInherit,ObjectInherit','None','Allow'))
        Set-Acl -LiteralPath $settingsFolder -AclObject $settingsAcl
        if ($shared.Invalid) {
            $invalidRetained=Join-Path $settingsFolder ('monitor.invalid-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N')+'.json')
            Move-Item -LiteralPath $serviceSettings -Destination $invalidRetained
            Write-Warning 'Invalid saved timing was retained and recovered automatically.'
        }
        [IO.File]::WriteAllText($serviceSettings,($timing|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
        New-ItemProperty -LiteralPath $serviceRegistry -Name Environment -PropertyType MultiString -Value @(('DOTNET_BUNDLE_EXTRACT_BASE_DIR='+(Join-Path $auditFolder 'runtime-cache'))) -Force | Out-Null
        Start-Service -Name $serviceName
        $controller=Get-Service -Name $serviceName
        try { $controller.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(30)) } finally { $controller.Dispose() }
        Remove-ItemProperty -LiteralPath $serviceRegistry -Name SetupWasRunning -ErrorAction SilentlyContinue
        if ($previousCopy) { Remove-Item -LiteralPath $previousCopy; $previousCopy=$null }
    }
    catch {
        $installError=$_
        try {
            $current=Get-CimInstance Win32_Service -Filter "Name = '$serviceName'"
            if ($current) { Stop-GpsExistingService $current }
            if ($existing) {
                if ((-not $originalCopyExisted -or $originalMoved) -and (Test-Path -LiteralPath $serviceExe)) { Remove-Item -LiteralPath $serviceExe }
                if ($previousCopy -and (Test-Path -LiteralPath $previousCopy)) { Move-Item -LiteralPath $previousCopy -Destination $serviceExe; $previousCopy=$null }
                if ($changedExisting) {
                    $oldStart=if ($existing.StartMode -eq 'Auto') { 'auto' } elseif ($existing.StartMode -eq 'Disabled') { 'disabled' } else { 'demand' }
                    Invoke-GpsServiceController -Arguments ('config {0} binPath= "{1}" start= {2} obj= "{3}"' -f $serviceName,$existing.PathName.Replace('"','\"'),$oldStart,$existing.StartName)
                    if ($originalRegistry.RequiredPrivileges) { Invoke-GpsServiceController -Arguments ("privs $serviceName "+($originalRegistry.RequiredPrivileges -join '/')) }
                    else { Remove-ItemProperty -LiteralPath $serviceRegistry -Name RequiredPrivileges -ErrorAction SilentlyContinue }
                    if ($originalRegistry.Environment) { New-ItemProperty -LiteralPath $serviceRegistry -Name Environment -PropertyType MultiString -Value $originalRegistry.Environment -Force | Out-Null }
                    else { Remove-ItemProperty -LiteralPath $serviceRegistry -Name Environment -ErrorAction SilentlyContinue }
                }
                if (-not $shared.Invalid -and $null -ne $originalSettings) { [IO.File]::WriteAllBytes($serviceSettings,$originalSettings) }
                foreach ($folder in $previousAcls.Keys) { Set-Acl -LiteralPath $folder -AclObject $previousAcls[$folder] }
                if ($existing.StartName -eq $serviceAccount) { Invoke-GpsClockPermission -Operation Grant -Path $source.FullName }
                else { Invoke-GpsClockPermission -Operation Revoke -Path $source.FullName }
                if ($originallyRunning) { Start-Service -Name $serviceName }
            }
            else {
                Invoke-GpsClockPermission -Operation Revoke -Path $source.FullName
                if ((-not $originalCopyExisted -or $originalMoved) -and (Test-Path -LiteralPath $serviceExe)) { Remove-Item -LiteralPath $serviceExe }
                if ($registered) { Invoke-GpsServiceController -Arguments "delete $serviceName" }
                if ($previousCopy -and (Test-Path -LiteralPath $previousCopy)) { Move-Item -LiteralPath $previousCopy -Destination $serviceExe; $previousCopy=$null }
                if ((Test-Path -LiteralPath $serviceFolder -PathType Container) -and @(Get-ChildItem -LiteralPath $serviceFolder -Force).Count -eq 0) { Remove-Item -LiteralPath $serviceFolder }
            }
        }
        catch { Write-Warning ('Service setup rollback could not finish: '+$_.Exception.Message) }
        throw $installError
    }
    Get-Service -Name $serviceName | Select-Object Name,DisplayName,Status,StartType
    return
}
$expectedImage = '^"' + [regex]::Escape($serviceExe) + '" --service S-[0-9]+(?:-[0-9]+)+$'
if ($existing -and ($existing.PathName -notmatch $expectedImage -or $existing.StartName -notin @($serviceAccount, 'NT AUTHORITY\LocalService'))) {
    throw 'The registered service does not match the GPS Control executable and account. It was preserved.'
}
if (-not $existing -and $Action -ne 'Remove') { throw 'GPS Control Receiver is not installed.' }
if ($Action -eq 'Start') {
    Start-Service -Name $serviceName
    Get-Service -Name $serviceName | Select-Object Name, DisplayName, Status, StartType
    return
}

$clockPermissionExecutable = $null
if ($Action -eq 'Remove' -and (Test-Path -LiteralPath $serviceFolder)) {
    $protectedFolder = Get-Item -LiteralPath $serviceFolder -Force
    if (-not $protectedFolder.PSIsContainer -or $protectedFolder.FullName -ne $serviceFolder -or
        ($protectedFolder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected service folder. The executable and registration were preserved.'
    }
    if (Test-Path -LiteralPath $serviceExe) {
        $protectedExe = Get-Item -LiteralPath $serviceExe -Force
        if ($protectedExe.PSIsContainer -or ($protectedExe.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $protectedExe.VersionInfo.ProductName -ne 'GPS Control' -or
            $protectedExe.VersionInfo.ProductVersion -notmatch '^\d+\.\d+\.\d+$' -or
            [version]$protectedExe.VersionInfo.ProductVersion -lt [version]'2.0.1') {
            throw 'The file in the service folder is not a recognized GPS Control executable. It was preserved.'
        }
        $clockPermissionExecutable = $protectedExe.FullName
    }
}
if ($Action -eq 'Remove' -and $null -eq $clockPermissionExecutable) {
    $caller = Get-Item -LiteralPath $Executable -Force
    if ($caller.PSIsContainer -or ($caller.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $caller.Name -ne 'GPSControl.exe' -or $caller.VersionInfo.ProductName -ne 'GPS Control' -or
        $caller.VersionInfo.ProductVersion -notmatch '^\d+\.\d+\.\d+$' -or
        [version]$caller.VersionInfo.ProductVersion -lt [version]'2.0.1') {
        throw 'Choose a recognized GPSControl.exe release to revoke clock permission when the protected copy is missing.'
    }
    $clockPermissionExecutable = $caller.FullName
}

if ($existing) {
    $serviceProcess = if ($existing.ProcessId -gt 0) {
        Get-Process -Id $existing.ProcessId -ErrorAction SilentlyContinue
    }
    $controller = Get-Service -Name $serviceName
    try {
        if ($controller.Status -ne 'Stopped') { $controller.Stop() }
        $controller.WaitForStatus([ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(20))
        if ($serviceProcess -and -not $serviceProcess.WaitForExit(20000)) {
            throw 'The receiver process is still closing. Retry the service command once it exits.'
        }
    }
    finally {
        $controller.Dispose()
        if ($serviceProcess) { $serviceProcess.Dispose() }
    }
}
if ($Action -eq 'Stop') {
    'GPS Control Receiver has stopped.'
    return
}

Invoke-GpsClockPermission -Operation Revoke -Path $clockPermissionExecutable
# Preserve the stopped registration until the copy has been deleted. A locked
# file can then be removed by retrying the same command.
if (Test-Path -LiteralPath $serviceExe) {
    try { Remove-Item -LiteralPath $serviceExe }
    catch { throw "Could not remove the protected GPS Control copy. Close any app using it and retry Remove. $($_.Exception.Message)" }
}
if ($existing) { Invoke-GpsServiceController -Arguments "delete $serviceName" }
if ((Test-Path -LiteralPath $serviceFolder -PathType Container) -and
    @(Get-ChildItem -LiteralPath $serviceFolder -Force).Count -eq 0) {
    Remove-Item -LiteralPath $serviceFolder
}
'GPS Control Receiver was removed.'
