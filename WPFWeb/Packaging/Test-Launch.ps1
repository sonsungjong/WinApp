# Starts two WPFWeb processes and checks that the second one stays open.
param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [switch]$SelfContained,
    [ValidateSet('', 'evergreen', 'bundled')][string]$ExpectedRuntime = ''
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $ExePath)) { throw "Executable not found: $ExePath" }

$logPath = Join-Path $env:LOCALAPPDATA 'WPFWeb\logs\browser.log'
$logDirectory = Split-Path -Parent $logPath
if (-not (Test-Path -LiteralPath $logDirectory)) {
    New-Item -ItemType Directory -Path $logDirectory | Out-Null
}
if (-not (Test-Path -LiteralPath $logPath)) {
    [IO.File]::WriteAllText($logPath, '')
}

function Start-BrowserProcess([string]$Path) {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $Path
    $start.Arguments = '--url about:blank'
    $start.WorkingDirectory = (Split-Path -Parent $Path)
    $start.UseShellExecute = $false
    if ($SelfContained) {
        # A machine without the shared .NET runtime must still be able to start.
        $start.EnvironmentVariables['DOTNET_MULTILEVEL_LOOKUP'] = '0'
        $start.EnvironmentVariables['DOTNET_ROOT'] = 'C:\WPFWebMissingDotNetRuntime'
    }
    return [Diagnostics.Process]::Start($start)
}

function Wait-MainWindow($Process, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        $Process.Refresh()
        if ($Process.HasExited) { throw "Process $($Process.Id) exited early with code $($Process.ExitCode)." }
        if ($Process.MainWindowHandle -ne [IntPtr]::Zero) { return }
        Start-Sleep -Milliseconds 200
    }
    $Process.Refresh()
    if ($Process.HasExited) { throw "Process $($Process.Id) exited early with code $($Process.ExitCode)." }
    throw "Process $($Process.Id) did not open a window within $Seconds seconds."
}

function Wait-ProfileLog([int]$ProcessId, [int]$Seconds) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    $pattern = 'pid=' + $ProcessId + ' profile='
    while ((Get-Date) -lt $deadline) {
        $text = [IO.File]::ReadAllText($logPath)
        $lines = @($text -split "`r?`n" | Where-Object { $_ -match $pattern })
        if ($lines.Count -gt 0) { return $lines[-1] }
        Start-Sleep -Milliseconds 200
    }
    throw "Process $ProcessId did not record a WebView2 profile. Log: $logPath"
}

function Stop-BrowserProcess($Process) {
    if ($null -eq $Process -or $Process.HasExited) { return }
    try { [void]$Process.CloseMainWindow() } catch { }
    if (-not $Process.WaitForExit(8000)) {
        try { $Process.Kill() } catch { }
        [void]$Process.WaitForExit(5000)
    }
}

$first = $null
$second = $null
try {
    $first = Start-BrowserProcess $ExePath
    Wait-MainWindow $first 30
    $firstLine = Wait-ProfileLog $first.Id 45
    Start-Sleep -Seconds 2

    $second = Start-BrowserProcess $ExePath
    Wait-MainWindow $second 30
    $secondLine = Wait-ProfileLog $second.Id 45
    Start-Sleep -Seconds 8

    $first.Refresh()
    $second.Refresh()
    if ($first.HasExited) { throw "The first window closed on its own. Exit code $($first.ExitCode). $firstLine" }
    if ($second.HasExited) { throw "The additional window closed on its own. Exit code $($second.ExitCode). $secondLine" }

    $newLog = [IO.File]::ReadAllText($logPath)
    foreach ($process in @($first, $second)) {
        $failures = @($newLog -split "`r?`n" | Where-Object {
            $_ -match ('pid=' + $process.Id + ' ') -and ($_ -match 'Exception|failed')
        })
        if ($failures.Count -gt 0) {
            throw "Process $($process.Id) started a window but WebView2 failed:`n$($failures -join "`n")"
        }
    }

    if ($firstLine -notmatch 'folder=(.+)$') { throw "Could not read the first profile folder: $firstLine" }
    $firstFolder = $Matches[1].Trim()
    if ($secondLine -notmatch 'folder=(.+)$') { throw "Could not read the second profile folder: $secondLine" }
    $secondFolder = $Matches[1].Trim()
    if ($firstFolder -eq $secondFolder) {
        throw "Both windows attached to the same WebView2 profile: $firstFolder"
    }
    $exeDirectory = [IO.Path]::GetFullPath((Split-Path -Parent $ExePath))
    foreach ($folder in @($firstFolder, $secondFolder)) {
        $full = [IO.Path]::GetFullPath($folder)
        if ($full.StartsWith($exeDirectory, [StringComparison]::OrdinalIgnoreCase)) {
            throw "WebView2 profile was created next to the executable: $full"
        }
    }
    if ($ExpectedRuntime -eq 'evergreen') {
        if ($firstLine -notmatch 'runtime=evergreen;' -or $secondLine -notmatch 'runtime=evergreen;') {
            throw "Expected the installed Evergreen runtime.`n$firstLine`n$secondLine"
        }
    }
    if ($ExpectedRuntime -eq 'bundled') {
        if ($firstLine -notmatch 'runtime=.*\\WebView2Runtime;' -or $secondLine -notmatch 'runtime=.*\\WebView2Runtime;') {
            throw "Expected the bundled fixed WebView2 runtime.`n$firstLine`n$secondLine"
        }
    }

    Write-Host "First window stayed open: $firstLine"
    Write-Host "Additional window stayed open: $secondLine"
}
finally {
    Stop-BrowserProcess $second
    Stop-BrowserProcess $first
}
