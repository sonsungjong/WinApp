# Publishes a self-contained WPFWeb build, bundles a fixed WebView2 runtime,
# and produces an MSI that installs on a new computer with no internet access.
param(
    [switch]$SkipLaunch,
    [switch]$SkipInstall
)

$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$projectRoot = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $projectRoot 'artifacts'
$publish = Join-Path $artifacts 'publish'
$cache = Join-Path $artifacts 'cache'
$work = Join-Path $artifacts 'msi-work'
$icon = Join-Path $projectRoot 'Resources\app.ico'
$config = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Package.config.json') -Raw | ConvertFrom-Json
$minimumRuntime = [version]'143.0.3650.58'
$fallbackCab = 'https://github.com/libnyanpasu/webview2-runtime-archive/releases/download/158.0.4370.33/Microsoft.WebView2.FixedVersionRuntime.x64.cab'
$fallbackHash = '835da387df67797f710881f553bb6934d98f24d08e370456f48d38ed4e072b62'

function Invoke-Checked([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE" }
}

function Get-FixedRuntimeCabUrl {
    try {
        $page = Invoke-WebRequest -Uri 'https://developer.microsoft.com/en-us/microsoft-edge/webview2/' -UseBasicParsing
        $content = $page.Content.Replace('\/', '/')
        $regex = [regex]'https://msedge\.sf\.dl\.delivery\.mp\.microsoft\.com[^"''\s<>]+Microsoft\.WebView2\.FixedVersionRuntime\.(\d+\.\d+\.\d+\.\d+)\.x64\.cab'
        $bestUrl = $null
        $bestVersion = $null
        foreach ($match in $regex.Matches($content)) {
            $version = [version]$match.Groups[1].Value
            if ($version -lt $minimumRuntime) { continue }
            if ($null -eq $bestVersion -or $version -gt $bestVersion) {
                $bestVersion = $version
                $bestUrl = $match.Value
            }
        }
        if ($bestUrl) {
            Write-Host "Using WebView2 fixed runtime $bestVersion from Microsoft"
            return $bestUrl
        }
    }
    catch {
        Write-Host "Could not read the Microsoft download page: $($_.Exception.Message)"
    }

    Write-Host "Using the pinned WebView2 runtime 158.0.4370.33 mirror"
    return $fallbackCab
}

function Get-FileSha256([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($Path)
    try { return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '').ToLowerInvariant() }
    finally { $stream.Dispose(); $sha.Dispose() }
}

function Install-FixedRuntime([string]$PublishDirectory) {
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    $url = Get-FixedRuntimeCabUrl
    $fileName = [IO.Path]::GetFileName(([Uri]$url).AbsolutePath)
    $cabPath = Join-Path $cache $fileName
    if (-not (Test-Path -LiteralPath $cabPath)) {
        Write-Host "Downloading $url"
        (New-Object System.Net.WebClient).DownloadFile($url, $cabPath)
    }
    $header = New-Object byte[] 4
    $stream = [IO.File]::OpenRead($cabPath)
    try { [void]$stream.Read($header, 0, 4) } finally { $stream.Dispose() }
    if ([Text.Encoding]::ASCII.GetString($header) -ne 'MSCF') { throw "Downloaded file is not a cabinet: $cabPath" }
    if ($url -eq $fallbackCab) {
        $hash = Get-FileSha256 $cabPath
        if ($hash -ne $fallbackHash) { throw "Unexpected WebView2 runtime hash: $hash" }
    }

    $extract = Join-Path $cache ("extract-" + [IO.Path]::GetFileNameWithoutExtension($fileName))
    $existing = Get-ChildItem -LiteralPath $extract -Recurse -Filter msedgewebview2.exe -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $existing) {
        if (Test-Path -LiteralPath $extract) { Remove-Item -LiteralPath $extract -Recurse -Force }
        New-Item -ItemType Directory -Path $extract -Force | Out-Null
        Write-Host "Extracting WebView2 runtime"
        & "$env:SystemRoot\System32\expand.exe" $cabPath -F:* $extract
        if ($LASTEXITCODE -ne 0) { throw "expand.exe failed with exit code $LASTEXITCODE" }
        $existing = Get-ChildItem -LiteralPath $extract -Recurse -Filter msedgewebview2.exe | Select-Object -First 1
    }
    if (-not $existing) { throw "msedgewebview2.exe was not found in $cabPath" }
    $runtimeInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($existing.FullName)
    $runtimeText = "$($runtimeInfo.ProductVersion) $($runtimeInfo.FileVersion)"
    if ($runtimeText -notmatch '(\d+\.\d+\.\d+\.\d+)') {
        throw "Could not read the WebView2 runtime version from $($existing.FullName)"
    }
    $runtimeVersion = [version]$Matches[1]
    if ($runtimeVersion -lt $minimumRuntime) {
        throw "WebView2 runtime $runtimeVersion is older than the SDK requirement $minimumRuntime"
    }
    Write-Host "Bundled WebView2 runtime $runtimeVersion"

    $target = Join-Path $PublishDirectory 'WebView2Runtime'
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    & robocopy $existing.DirectoryName $target /E /NFL /NDL /NJH /NJS /nc /ns /np
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE" }
}

function Install-MsiPackage([string]$MsiPath, [string]$ProductCode) {
    $log = Join-Path $artifacts 'install.log'
    $arguments = "/i `"$MsiPath`" /qn /norestart /l*v `"$log`""
    $process = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0 -and $process.ExitCode -ne 3010) {
        throw "Install failed with exit code $($process.ExitCode). See $log"
    }
    Set-Content -LiteralPath (Join-Path $artifacts 'installed-product-code.txt') -Value $ProductCode -Encoding ascii
}

function Uninstall-MsiPackage([string]$ProductCode) {
    $log = Join-Path $artifacts 'uninstall.log'
    $arguments = "/x $ProductCode /qn /norestart /l*v `"$log`""
    $process = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0 -and $process.ExitCode -ne 3010 -and $process.ExitCode -ne 1605) {
        throw "Uninstall failed with exit code $($process.ExitCode). See $log"
    }
}

$builtExe = Join-Path $projectRoot 'bin\Release\net10.0-windows\WPFWeb.exe'
if (-not $SkipLaunch) {
    Write-Host 'Checking two windows against the machine WebView2 runtime'
    & (Join-Path $PSScriptRoot 'Test-Launch.ps1') -ExePath $builtExe -ExpectedRuntime evergreen
}

if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
Write-Host 'Publishing the self-contained app'
Invoke-Checked 'dotnet' @(
    'publish', (Join-Path $projectRoot 'WPFWeb.csproj'),
    '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-o', $publish,
    '-p:DebugType=none', '-p:DebugSymbols=false'
)
Install-FixedRuntime $publish

$publishedExe = Join-Path $publish 'WPFWeb.exe'
if (-not $SkipLaunch) {
    Write-Host 'Checking two windows against the bundled runtime, without the shared .NET runtime'
    & (Join-Path $PSScriptRoot 'Test-Launch.ps1') -ExePath $publishedExe -SelfContained -ExpectedRuntime bundled
}

$version = [version]([Diagnostics.FileVersionInfo]::GetVersionInfo($publishedExe).FileVersion)
$msiPath = Join-Path $artifacts ("WPFWeb-{0}-win-x64.msi" -f $version.ToString(3))
Write-Host "Building $msiPath"
& (Join-Path $PSScriptRoot 'New-Msi.ps1') -PayloadDirectory $publish -OutputPath $msiPath -WorkDirectory $work -IconPath $icon -Version $version -Config $config
if (-not (Test-Path -LiteralPath $msiPath)) { throw "MSI was not created: $msiPath" }
$hash = Get-FileSha256 $msiPath
Set-Content -LiteralPath ($msiPath + '.sha256') -Value ($hash + '  ' + [IO.Path]::GetFileName($msiPath)) -Encoding ascii
Write-Host "MSI sha256: $hash"

if (-not $SkipInstall) {
    $productCode = (Get-Content -LiteralPath ($msiPath + '.productcode.txt') -Raw).Trim()
    Write-Host "Installing $productCode"
    try {
        Uninstall-MsiPackage $productCode
        Install-MsiPackage $msiPath $productCode
        $installedExe = Join-Path $env:LOCALAPPDATA 'Programs\WPFWeb\WPFWeb.exe'
        if (-not (Test-Path -LiteralPath $installedExe)) { throw "Installed executable not found: $installedExe" }
        if (-not (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\WPFWeb\coreclr.dll'))) {
            throw 'The installed app is missing the bundled .NET runtime.'
        }
        if (-not (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\WPFWeb\WebView2Runtime\msedgewebview2.exe'))) {
            throw 'The installed app is missing the bundled WebView2 runtime.'
        }
        $desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'WPF Web Browser.lnk'
        if (-not (Test-Path -LiteralPath $desktopLink)) { throw "Desktop shortcut was not created: $desktopLink" }
        if (-not $SkipLaunch) {
            Write-Host 'Checking two windows from the installed copy'
            & (Join-Path $PSScriptRoot 'Test-Launch.ps1') -ExePath $installedExe -SelfContained -ExpectedRuntime bundled
        }
    }
    finally {
        Write-Host 'Removing the test installation'
        Uninstall-MsiPackage $productCode
    }
}

Write-Host "Ready: $msiPath"
