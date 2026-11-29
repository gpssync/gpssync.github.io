[CmdletBinding()]
param(
    [string] $Dotnet = 'dotnet.exe',
    [string] $InnoCompiler,
    [string] $OutputRoot,
    [ValidateSet('win-x64', 'win-x86')]
    [string] $RuntimeIdentifier = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$outputRootPath = if ($OutputRoot) { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot) } else { $projectRoot }
$projectFile = Join-Path $projectRoot 'src\GPSControl\GPSControl.csproj'
if (-not $InnoCompiler) {
    $compilerCandidates = @(
        (Join-Path $projectRoot '.build-tools\inno6\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    $InnoCompiler = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $InnoCompiler -or -not (Test-Path -LiteralPath $InnoCompiler -PathType Leaf)) {
    throw 'Inno Setup 6 compiler not found. Install the official compiler or supply -InnoCompiler with the full ISCC.exe path.'
}
$scratchRoot = Join-Path $projectRoot '.build-tools'
$scratch = Join-Path $scratchRoot ('package-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $scratch 'stage'
New-Item -Path $stage -ItemType Directory -Force | Out-Null
try {
    & $Dotnet publish $projectFile -c Release -r $RuntimeIdentifier -o $stage --disable-build-servers '-p:GPSControlSingleExe=true'
    if ($LASTEXITCODE -ne 0) { throw "Release publish failed ($LASTEXITCODE)." }
    $app = Join-Path $stage 'GPSControl.exe'
    $publishedFiles = @(Get-ChildItem -LiteralPath $stage -Recurse -File)
    if ($publishedFiles.Count -ne 1 -or $publishedFiles[0].FullName -ne $app) {
        throw 'The self-contained publish must produce GPSControl.exe alone.'
    }
    $version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($app).ProductVersion
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Expected a release version in the app metadata, found '$version'." }
    foreach ($format in @(@('guides', 'docx'), @('pdf', 'pdf'))) {
        $manualFolder = "docs\$($format[0])"
        $stagedManualFolder = Join-Path $stage $manualFolder
        New-Item -Path $stagedManualFolder -ItemType Directory -Force | Out-Null
        foreach ($guide in 'User-Guide', 'Engineering-Guide', 'Quick-Start-Guide') {
            $fileName = "GPS-Control-$version-$guide.$($format[1])"
            $manual = Join-Path $projectRoot "$manualFolder\$fileName"
            if (-not (Test-Path -LiteralPath $manual -PathType Leaf) -or (Get-Item -LiteralPath $manual).Length -eq 0) {
                throw "The release manual is missing or empty: $manual"
            }
            Copy-Item -LiteralPath $manual -Destination (Join-Path $stagedManualFolder $fileName)
        }
    }
    $license = Join-Path $projectRoot 'docs\EULA.txt'
    if (-not (Test-Path -LiteralPath $license -PathType Leaf) -or (Get-Item -LiteralPath $license).Length -eq 0) {
        throw 'The end-user license must be supplied before packaging.'
    }
    Copy-Item -LiteralPath $license -Destination (Join-Path $stage 'EULA.txt')
    $licenseStage = Join-Path $stage 'docs\licenses'
    New-Item -Path $licenseStage -ItemType Directory -Force | Out-Null
    $assets = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $projectFile) 'obj\project.assets.json') -Raw | ConvertFrom-Json
    $packageRoots = @($assets.packageFolders.PSObject.Properties.Name)
    function Find-PackageFolder([string] $RelativePath) {
        foreach ($packageRoot in $packageRoots) {
            $candidate = Join-Path $packageRoot $RelativePath
            if (Test-Path -LiteralPath $candidate -PathType Container) { return $candidate }
        }
        throw "Restored runtime package not found: $RelativePath"
    }
    function Copy-PackageNotices([string] $PackageFolder, [string] $Name, [string] $FallbackLicense) {
        $packageLicense = Get-ChildItem -LiteralPath $PackageFolder -File -Filter 'LICENSE*' | Select-Object -First 1
        if ($packageLicense) { $licenseSource = $packageLicense.FullName }
        elseif ($FallbackLicense) { $licenseSource = $FallbackLicense }
        else { throw "A runtime license is missing: $PackageFolder" }
        Copy-Item -LiteralPath $licenseSource -Destination (Join-Path $licenseStage ($Name + '-LICENSE.txt'))
        $notices = Get-ChildItem -LiteralPath $PackageFolder -File | Where-Object Name -Match 'THIRD.?PARTY.?NOTICES' | Select-Object -First 1
        if ($notices) { Copy-Item -LiteralPath $notices.FullName -Destination (Join-Path $licenseStage ($Name + '-THIRD-PARTY-NOTICES.txt')) }
    }
    $runtimeName = "Microsoft.NETCore.App.Runtime.$RuntimeIdentifier"
    $runtime = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies | Where-Object name -EQ $runtimeName | Select-Object -First 1
    if (-not $runtime -or $runtime.version -notmatch '^\[(\d+\.\d+\.\d+),') { throw 'The exact restored .NET runtime version could not be determined.' }
    $runtimeVersion = $Matches[1]
    $runtimeFolder = Find-PackageFolder ($runtimeName.ToLowerInvariant() + '/' + $runtimeVersion)
    $runtimeLicense = Get-ChildItem -LiteralPath $runtimeFolder -File -Filter 'LICENSE*' | Select-Object -First 1
    if (-not $runtimeLicense) { throw 'The redistributed .NET runtime license is missing.' }
    Copy-PackageNotices $runtimeFolder '.NET-Runtime' ''
    $desktopFolder = Find-PackageFolder ("microsoft.windowsdesktop.app.runtime.$RuntimeIdentifier/$runtimeVersion")
    Copy-PackageNotices $desktopFolder '.NET-WindowsDesktop' ''
    $dotnetRoot = Split-Path -Parent (Get-Command $Dotnet -ErrorAction Stop).Source
    foreach ($notice in @(@('LICENSE.txt', '.NET-LICENSE.txt'), @('ThirdPartyNotices.txt', '.NET-THIRD-PARTY-NOTICES.txt'))) {
        $noticeSource = Join-Path $dotnetRoot $notice[0]
        if (Test-Path -LiteralPath $noticeSource -PathType Leaf) {
            Copy-Item -LiteralPath $noticeSource -Destination (Join-Path $licenseStage $notice[1])
        }
    }
    foreach ($packageName in @('System.IO.Ports', 'System.Management', 'System.ServiceProcess.ServiceController', 'System.CodeDom')) {
        $package = $assets.libraries.PSObject.Properties | Where-Object Name -Like ($packageName + '/*') | Select-Object -First 1
        if (-not $package) { continue }
        $packageFolder = Find-PackageFolder $package.Value.path
        [xml]$packageMetadata = Get-Content -LiteralPath (Join-Path $packageFolder ($packageName.ToLowerInvariant() + '.nuspec'))
        if ($packageMetadata.package.metadata.license.InnerText -ne 'MIT') { throw "Review the component license before packaging: $packageName" }
        # These Microsoft runtime packages declare MIT in their NuGet metadata;
        # their runtime pack supplies the common .NET Foundation MIT notice.
        Copy-PackageNotices $packageFolder $packageName $runtimeLicense.FullName
    }
    $payload = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object {
        [ordered]@{ file = [IO.Path]::GetRelativePath($stage, $_.FullName); bytes = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    if ($payload.Count -lt 10) { throw 'Expected the application, EULA, six platform manuals and runtime license notices.' }
    $exportFolder = Join-Path $outputRootPath 'export'
    $export = Join-Path $exportFolder "GPSControl-$version-$RuntimeIdentifier-Setup.exe"
    if (Test-Path -LiteralPath $export) { throw "Installer already exists: $export" }
    New-Item -Path $exportFolder -ItemType Directory -Force | Out-Null
    $compilerArguments = @(
        "/DAppVersion=$version", "/DAppRuntime=$RuntimeIdentifier", "/DSourceDir=$stage", "/DOutputDir=$exportFolder",
        ("/DAppIcon=" + (Join-Path $projectRoot 'images and icons\GPSControl.ico')),
        (Join-Path $PSScriptRoot 'GPSControl.iss')
    )
    & $InnoCompiler @compilerArguments
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $export -PathType Leaf)) { throw "Integrated installer build failed ($LASTEXITCODE)." }
    $standaloneFolder = Join-Path $outputRootPath "bin\$RuntimeIdentifier"
    New-Item -Path $standaloneFolder -ItemType Directory -Force | Out-Null
    Copy-Item -LiteralPath $app -Destination (Join-Path $standaloneFolder 'GPSControl.exe')
    $installerHash = (Get-FileHash -LiteralPath $export -Algorithm SHA256).Hash.ToLowerInvariant()
    [ordered]@{
        version = $version; runtime = $RuntimeIdentifier; engine = 'Inno Setup'; automaticService = 'GPSControlReceiver';
        installer = [IO.Path]::GetFileName($export); bytes = (Get-Item -LiteralPath $export).Length; sha256 = $installerHash; payload = $payload
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath ($export + '.manifest.json') -Encoding utf8
    Get-FileHash -LiteralPath $export -Algorithm SHA256
}
finally {
    if (Test-Path -LiteralPath $scratch) {
        $resolvedScratch = (Resolve-Path -LiteralPath $scratch).Path
        if (-not $resolvedScratch.StartsWith($scratchRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Unexpected package work path: $resolvedScratch"
        }
        Remove-Item -LiteralPath $resolvedScratch -Recurse -Force
    }
}
