# Builds a per-machine MSI with the Windows Installer automation API.
# The package is self-contained: no WiX tool and no extra installer custom action.
param(
    [Parameter(Mandatory = $true)][string]$PayloadDirectory,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [Parameter(Mandatory = $true)][string]$WorkDirectory,
    [Parameter(Mandatory = $true)][string]$IconPath,
    [Parameter(Mandatory = $true)][version]$Version,
    [Parameter(Mandatory = $true)]$Config
)

$ErrorActionPreference = 'Stop'

function Invoke-MsiMethod($Object, [string]$Name, [object[]]$Arguments = @()) {
    $raw = [object[]]::new($Arguments.Count)
    for ($i = 0; $i -lt $Arguments.Count; ++$i) { $raw[$i] = $Arguments[$i].PSObject.BaseObject }
    return $Object.GetType().InvokeMember($Name, [Reflection.BindingFlags]::InvokeMethod, $null, $Object, $raw)
}

function Set-MsiProperty($Object, [string]$Name, [object[]]$Arguments) {
    $raw = [object[]]::new($Arguments.Count)
    for ($i = 0; $i -lt $Arguments.Count; ++$i) { $raw[$i] = $Arguments[$i].PSObject.BaseObject }
    $null = $Object.GetType().InvokeMember($Name, [Reflection.BindingFlags]::SetProperty, $null, $Object, $raw)
}

function Release-MsiObject($Object) {
    if ($null -ne $Object) { $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($Object) }
}

function Get-StableMsiGuid([string]$Name) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes("WPFWeb:$Name"))
    }
    finally { $sha.Dispose() }
    $guidBytes = New-Object byte[] 16
    [Array]::Copy($bytes, $guidBytes, 16)
    return ([guid]::new($guidBytes)).ToString('B').ToUpperInvariant()
}

function Get-RelativePath([string]$BasePath, [string]$TargetPath) {
    $baseFull = [IO.Path]::GetFullPath($BasePath)
    if (-not $baseFull.EndsWith('\')) { $baseFull += '\' }
    $baseUri = New-Object Uri $baseFull
    $targetUri = New-Object Uri ([IO.Path]::GetFullPath($TargetPath))
    return ([Uri]::UnescapeDataString($baseUri.MakeRelativeUri($targetUri).ToString())).Replace('/', '\')
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $null
$tableColumns = @{}

function Invoke-MsiSql([string]$Sql, [object[]]$Values = @()) {
    $view = $null
    $record = $null
    try {
        $view = Invoke-MsiMethod $database 'OpenView' @($Sql)
        if ($Values.Count) {
            $record = Invoke-MsiMethod $installer 'CreateRecord' @($Values.Count)
            for ($i = 0; $i -lt $Values.Count; ++$i) {
                $value = $Values[$i]
                if ($null -eq $value -or ($value -is [string] -and $value.Length -eq 0)) { continue }
                if ($value -is [int]) { Set-MsiProperty $record 'IntegerData' @(($i + 1), $value) }
                else { Set-MsiProperty $record 'StringData' @(($i + 1), [string]$value) }
            }
            $null = Invoke-MsiMethod $view 'Execute' @($record)
        }
        else { $null = Invoke-MsiMethod $view 'Execute' }
    }
    catch { throw "MSI SQL failed: $Sql -- $($_.Exception.Message)" }
    finally {
        if ($view) { $null = Invoke-MsiMethod $view 'Close' }
        Release-MsiObject $record
        Release-MsiObject $view
    }
}

function Add-MsiRow([string]$Table, [object[]]$Values) {
    $placeholders = (@('?') * $Values.Count) -join ','
    $columns = $tableColumns[$Table]
    if ($columns.Count -ne $Values.Count) { throw "Incorrect column count for $Table ($($columns.Count) columns, $($Values.Count) values)" }
    Invoke-MsiSql ('INSERT INTO `' + $Table + '` (' + ($columns -join ',') + ') VALUES (' + $placeholders + ')') $Values
}

function Add-MsiStream([string]$Table, [string]$Key, [string]$Path) {
    $view = $null
    $record = $null
    try {
        $view = Invoke-MsiMethod $database 'OpenView' @('INSERT INTO `' + $Table + '` (`Name`,`Data`) VALUES (?,?)')
        $record = Invoke-MsiMethod $installer 'CreateRecord' @(2)
        Set-MsiProperty $record 'StringData' @(1, $Key)
        $null = Invoke-MsiMethod $record 'SetStream' @(2, $Path)
        $null = Invoke-MsiMethod $view 'Execute' @($record)
    }
    finally {
        if ($view) { $null = Invoke-MsiMethod $view 'Close' }
        Release-MsiObject $record
        Release-MsiObject $view
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $PayloadDirectory 'WPFWeb.exe'))) {
    throw "WPFWeb.exe is missing from $PayloadDirectory"
}
if (-not (Test-Path -LiteralPath (Join-Path $PayloadDirectory 'WebView2Runtime\msedgewebview2.exe'))) {
    throw "The fixed WebView2 runtime is missing from $PayloadDirectory\WebView2Runtime"
}
if (-not (Test-Path -LiteralPath (Join-Path $PayloadDirectory 'coreclr.dll'))) {
    throw "coreclr.dll is missing. The payload is not a self-contained .NET publish."
}

$files = @(Get-ChildItem -LiteralPath $PayloadDirectory -Recurse -File | Sort-Object FullName)
if ($files.Count -eq 0) { throw "No files to package in $PayloadDirectory" }
Write-Host ("Packaging {0} files" -f $files.Count)

New-Item -ItemType Directory -Path $WorkDirectory -Force | Out-Null
$cabDirectory = Join-Path $WorkDirectory 'cab'
if (Test-Path -LiteralPath $cabDirectory) { Remove-Item -LiteralPath $cabDirectory -Recurse -Force }
New-Item -ItemType Directory -Path $cabDirectory -Force | Out-Null

$ddf = @(
    '.OPTION EXPLICIT',
    '.Set Cabinet=ON',
    '.Set Compress=ON',
    '.Set CompressionType=MSZIP',
    '.Set MaxDiskSize=0',
    '.Set CabinetNameTemplate=payload.cab',
    ('.Set DiskDirectoryTemplate="' + $cabDirectory + '"'),
    ('.Set RptFileName="' + (Join-Path $WorkDirectory 'makecab.rpt') + '"'),
    ('.Set InfFileName="' + (Join-Path $WorkDirectory 'makecab.inf') + '"')
)
for ($i = 0; $i -lt $files.Count; ++$i) {
    $relative = Get-RelativePath $PayloadDirectory $files[$i].FullName
    $ddf += ('"{0}" F{1:D5}' -f $relative, ($i + 1))
}
$ddfPath = Join-Path $WorkDirectory 'payload.ddf'
$ddf | Set-Content -LiteralPath $ddfPath -Encoding ascii
Push-Location $PayloadDirectory
try {
    $cabLog = Join-Path $WorkDirectory 'makecab-console.log'
    & "$env:SystemRoot\System32\makecab.exe" /F $ddfPath /V0 *> $cabLog
    if ($LASTEXITCODE -ne 0) { throw "Cabinet generation failed with exit code $LASTEXITCODE. See $cabLog" }
}
finally { Pop-Location }

if (Test-Path -LiteralPath $OutputPath) { Remove-Item -LiteralPath $OutputPath -Force }

try {
    $database = Invoke-MsiMethod $installer 'OpenDatabase' @($OutputPath, 3)
    "`r`n`r`n949`t_ForceCodepage`r`n" | Set-Content -LiteralPath (Join-Path $WorkDirectory '_ForceCodepage.idt') -Encoding ascii
    $null = Invoke-MsiMethod $database 'Import' @($WorkDirectory, '_ForceCodepage.idt')
    $schema = @(
        'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Property`)',
        'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)',
        'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)',
        'CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)',
        'CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)',
        'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` LONG NOT NULL PRIMARY KEY `File`)',
        'CREATE TABLE `MsiFileHash` (`File_` CHAR(72) NOT NULL, `Options` SHORT NOT NULL, `HashPart1` LONG NOT NULL, `HashPart2` LONG NOT NULL, `HashPart3` LONG NOT NULL, `HashPart4` LONG NOT NULL PRIMARY KEY `File_`)',
        'CREATE TABLE `CreateFolder` (`Directory_` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Directory_`, `Component_`)',
        'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` LONG NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)',
        'CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` CHAR(0) LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)',
        'CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(255) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72), `DisplayResourceDLL` CHAR(255), `DisplayResourceId` SHORT, `DescriptionResourceDLL` CHAR(255), `DescriptionResourceId` SHORT PRIMARY KEY `Shortcut`)',
        'CREATE TABLE `RemoveFile` (`FileKey` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) LOCALIZABLE, `DirProperty` CHAR(72) NOT NULL, `InstallMode` SHORT NOT NULL PRIMARY KEY `FileKey`)',
        'CREATE TABLE `Icon` (`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`)',
        'CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`)',
        'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Condition`)',
        'CREATE TABLE `AppSearch` (`Property` CHAR(72) NOT NULL, `Signature_` CHAR(72) NOT NULL PRIMARY KEY `Property`, `Signature_`)',
        'CREATE TABLE `RegLocator` (`Signature_` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL, `Name` CHAR(255), `Type` SHORT PRIMARY KEY `Signature_`)',
        'CREATE TABLE `Signature` (`Signature` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `MinVersion` CHAR(20), `MaxVersion` CHAR(20), `MinSize` LONG, `MaxSize` LONG, `MinDate` LONG, `MaxDate` LONG, `Languages` CHAR(255) PRIMARY KEY `Signature`)',
        'CREATE TABLE `CompLocator` (`Signature_` CHAR(72) NOT NULL, `ComponentId` CHAR(38) NOT NULL, `Type` SHORT PRIMARY KEY `Signature_`)',
        'CREATE TABLE `IniLocator` (`Signature_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `Section` CHAR(96) NOT NULL, `Key` CHAR(128) NOT NULL, `Field` SHORT, `Type` SHORT PRIMARY KEY `Signature_`)',
        'CREATE TABLE `DrLocator` (`Signature_` CHAR(72) NOT NULL, `Parent` CHAR(72), `Path` CHAR(255), `Depth` SHORT PRIMARY KEY `Signature_`, `Parent`, `Path`)',
        'CREATE TABLE `CustomAction` (`Action` CHAR(72) NOT NULL, `Type` SHORT NOT NULL, `Source` CHAR(72), `Target` CHAR(0), `ExtendedType` LONG PRIMARY KEY `Action`)',
        'CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
        'CREATE TABLE `InstallUISequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
        'CREATE TABLE `AdminExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
        'CREATE TABLE `AdminUISequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)'
    )
    foreach ($statement in $schema) {
        Invoke-MsiSql $statement
        $tableName = [regex]::Match($statement, 'CREATE TABLE `([^`]+)`').Groups[1].Value
        $tableColumns[$tableName] = @([regex]::Matches($statement, '`([^`]+)` (?:CHAR\(\d+\)|SHORT|LONG|OBJECT)') | ForEach-Object { '`' + $_.Groups[1].Value + '`' })
    }

    $productVersion = '{0}.{1}.{2}' -f $Version.Major, $Version.Minor, $Version.Build
    $productCode = Get-StableMsiGuid "Product:$productVersion"
    $folderName = [string]$Config.InstallFolderName
    $properties = [ordered]@{
        ProductCode = $productCode
        UpgradeCode = $Config.MsiUpgradeCode
        ProductName = $Config.DisplayName
        ProductVersion = $productVersion
        ProductLanguage = '1042'
        Manufacturer = $Config.Manufacturer
        INSTALLLEVEL = '1'
        ARPNOMODIFY = '1'
        ARPPRODUCTICON = 'AppIcon'
        REBOOT = 'ReallySuppress'
        ALLUSERS = '2'
        MSIINSTALLPERUSER = '1'
        WPF_SETUP_SCOPE = 'user'
        WPF_INSTALL_SUBDIR = $folderName
        WPF_CREATE_DESKTOP = '1'
        DefaultUIFont = 'Normal'
        SecureCustomProperties = 'OLDPRODUCTS;NEWERPRODUCTS;ALLUSERS;MSIINSTALLPERUSER;INSTALLFOLDER;WPF_PREVIOUS_INSTALLFOLDER;WPF_MACHINE_INSTALLFOLDER;WPF_USER_DESKTOP;WPF_MACHINE_DESKTOP;WPF_CREATE_DESKTOP;WPF_OPTIONS_SET;WPF_WINDOWS_BUILD'
    }
    foreach ($entry in $properties.GetEnumerator()) { Add-MsiRow 'Property' @($entry.Key, $entry.Value) }

    Add-MsiRow 'Directory' @('TARGETDIR', $null, 'SourceDir')
    Add-MsiRow 'Directory' @('ProgramFiles64Folder', 'TARGETDIR', '.')
    Add-MsiRow 'Directory' @('INSTALLFOLDER', 'ProgramFiles64Folder', $folderName)
    Add-MsiRow 'Directory' @('DesktopFolder', 'TARGETDIR', '.')
    Add-MsiRow 'Directory' @('ProgramMenuFolder', 'TARGETDIR', '.')
    Add-MsiRow 'Directory' @('AppMenuFolder', 'ProgramMenuFolder', $folderName)
    Add-MsiRow 'Feature' @('MainFeature', $null, $Config.DisplayName, $Config.Description, 1, 1, 'INSTALLFOLDER', 0)

    $directories = @{ '' = 'INSTALLFOLDER' }
    for ($i = 0; $i -lt $files.Count; ++$i) {
        if ((($i + 1) % 500) -eq 0) { Write-Host ("Indexed {0}/{1} files" -f ($i + 1), $files.Count) }
        $file = $files[$i]
        $relative = Get-RelativePath $PayloadDirectory $file.FullName
        $parent = [IO.Path]::GetDirectoryName($relative)
        $parts = @()
        if ($parent) { $parts = @($parent.Split('\')) }
        $current = ''
        $parentId = 'INSTALLFOLDER'
        foreach ($part in $parts) {
            $current = if ($current) { "$current\$part" } else { $part }
            if (-not $directories.ContainsKey($current)) {
                $directoryId = 'D{0:D5}' -f $directories.Count
                Add-MsiRow 'Directory' @($directoryId, $parentId, ("$directoryId|$part"))
                $directories[$current] = $directoryId
            }
            $parentId = $directories[$current]
        }

        $fileId = 'F{0:D5}' -f ($i + 1)
        $componentId = 'C{0:D5}' -f ($i + 1)
        Add-MsiRow 'Component' @($componentId, (Get-StableMsiGuid "Component:$relative"), $parentId, 256, $null, $fileId)
        Add-MsiRow 'FeatureComponents' @('MainFeature', $componentId)
        $fileVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName).FileVersion
        # Each MSI version field must fit in 16 bits. msquic.dll reports a revision
        # above 65535, and CostFinalize rejects the package (error 2725) if it is stored.
        $versionIsValid = $false
        if ($fileVersion -match '^(\d+)\.(\d+)\.(\d+)\.(\d+)$') {
            $versionIsValid = $true
            foreach ($part in $Matches[1..4]) {
                if ([uint64]$part -gt 65535) { $versionIsValid = $false }
            }
        }
        if (-not $versionIsValid) { $fileVersion = $null }
        $length = [int64]$file.Length
        if ($length -gt [int]::MaxValue) { throw "File is too large for MSI: $($file.FullName)" }
        Add-MsiRow 'File' @($fileId, $componentId, ("$fileId|$($file.Name)"), [int]$length, $fileVersion, $null, 0, ($i + 1))
        if (-not $fileVersion) {
            $hashRecord = Invoke-MsiMethod $installer 'FileHash' @($file.FullName, 0)
            try {
                $hashValues = @($fileId, 0)
                foreach ($part in 1..4) {
                    $hashValues += [int]$hashRecord.GetType().InvokeMember('IntegerData', [Reflection.BindingFlags]::GetProperty, $null, $hashRecord, @($part))
                }
                Add-MsiRow 'MsiFileHash' $hashValues
            }
            finally { Release-MsiObject $hashRecord }
        }
    }

    foreach ($directoryId in $directories.Values) { Add-MsiRow 'CreateFolder' @($directoryId, 'C00001') }
    Add-MsiRow 'Component' @('StartMenu', (Get-StableMsiGuid 'Component:StartMenu'), 'AppMenuFolder', 260, $null, 'InstalledMarker')
    Add-MsiRow 'FeatureComponents' @('MainFeature', 'StartMenu')
    Add-MsiRow 'Registry' @('InstalledMarker', -1, 'Software\WPFWeb\Installer', 'Installed', '#1', 'StartMenu')
    Add-MsiRow 'Registry' @('InstallDirectory', -1, 'Software\WPFWeb\Installer', 'InstallDirectory', '[INSTALLFOLDER]', 'StartMenu')
    Add-MsiRow 'Registry' @('DesktopChoice', -1, 'Software\WPFWeb\Installer', 'DesktopShortcut', '[WPF_DESKTOP_STATE]', 'StartMenu')
    Add-MsiRow 'Shortcut' @(
        'AppShortcut', 'AppMenuFolder', 'WPFWEB|WPF Web Browser', 'StartMenu',
        '[INSTALLFOLDER]WPFWeb.exe', $null, $Config.Description, $null, 'AppIcon', 0, 1, 'INSTALLFOLDER', $null, $null, $null, $null)
    Add-MsiRow 'RemoveFile' @('RemoveAppMenu', 'StartMenu', $null, 'AppMenuFolder', 2)

    Add-MsiRow 'Component' @('DesktopShortcut', (Get-StableMsiGuid 'Component:DesktopShortcut'), 'DesktopFolder', 324, 'WPF_CREATE_DESKTOP = "1"', 'DesktopMarker')
    Add-MsiRow 'FeatureComponents' @('MainFeature', 'DesktopShortcut')
    Add-MsiRow 'Registry' @('DesktopMarker', -1, 'Software\WPFWeb\Installer', 'DesktopShortcutInstalled', '#1', 'DesktopShortcut')
    Add-MsiRow 'Shortcut' @(
        'DesktopShortcut', 'DesktopFolder', 'WPFWEB|WPF Web Browser', 'DesktopShortcut',
        '[INSTALLFOLDER]WPFWeb.exe', $null, $Config.Description, $null, 'AppIcon', 0, 1, 'INSTALLFOLDER', $null, $null, $null, $null)
    Add-MsiRow 'AppSearch' @('WPF_PREVIOUS_INSTALLFOLDER', 'PreviousInstallLocation')
    Add-MsiRow 'RegLocator' @('PreviousInstallLocation', 1, 'Software\WPFWeb\Installer', 'InstallDirectory', 18)
    Add-MsiRow 'AppSearch' @('WPF_MACHINE_INSTALLFOLDER', 'MachineInstallLocation')
    Add-MsiRow 'RegLocator' @('MachineInstallLocation', 2, 'Software\WPFWeb\Installer', 'InstallDirectory', 18)
    Add-MsiRow 'AppSearch' @('WPF_USER_DESKTOP', 'UserDesktopChoice')
    Add-MsiRow 'RegLocator' @('UserDesktopChoice', 1, 'Software\WPFWeb\Installer', 'DesktopShortcut', 18)
    Add-MsiRow 'AppSearch' @('WPF_MACHINE_DESKTOP', 'MachineDesktopChoice')
    Add-MsiRow 'RegLocator' @('MachineDesktopChoice', 2, 'Software\WPFWeb\Installer', 'DesktopShortcut', 18)
    Add-MsiRow 'AppSearch' @('WPF_MACHINE_PROGRAMS', 'MachineProgramFiles')
    Add-MsiRow 'RegLocator' @('MachineProgramFiles', 2, 'SOFTWARE\Microsoft\Windows\CurrentVersion', 'ProgramFilesDir', 18)
    Add-MsiRow 'AppSearch' @('WPF_WINDOWS_BUILD', 'WindowsBuild')
    Add-MsiRow 'RegLocator' @('WindowsBuild', 2, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', 18)
    Add-MsiRow 'CustomAction' @('RestoreInstallDirectory', 51, 'INSTALLFOLDER', '[WPF_PREVIOUS_INSTALLFOLDER]', $null)
    Add-MsiRow 'CustomAction' @('RestoreMachineDirectory', 51, 'INSTALLFOLDER', '[WPF_MACHINE_INSTALLFOLDER]', $null)
    Add-MsiRow 'CustomAction' @('InitializeMachineScope', 51, 'WPF_SETUP_SCOPE', 'machine', $null)
    Add-MsiRow 'CustomAction' @('InitializeMachineDirectory', 51, 'INSTALLFOLDER', '[WPF_MACHINE_PROGRAMS]\[WPF_INSTALL_SUBDIR]', $null)
    Add-MsiRow 'CustomAction' @('RestoreDesktopEnabled', 51, 'WPF_CREATE_DESKTOP', '1', $null)
    Add-MsiRow 'CustomAction' @('RestoreDesktopDisabled', 51, 'WPF_CREATE_DESKTOP', $null, $null)
    Add-MsiRow 'CustomAction' @('RememberDesktopEnabled', 51, 'WPF_DESKTOP_STATE', '1', $null)
    Add-MsiRow 'CustomAction' @('RememberDesktopDisabled', 51, 'WPF_DESKTOP_STATE', '0', $null)

    Add-MsiRow 'Media' @(1, $files.Count, $null, '#payload.cab', $null, $null)
    Add-MsiStream 'Icon' 'AppIcon' $IconPath
    Add-MsiStream '_Streams' 'payload.cab' (Join-Path $cabDirectory 'payload.cab')
    Add-MsiRow 'Upgrade' @($Config.MsiUpgradeCode, $null, $productVersion, $null, 1, 'ALL', 'OLDPRODUCTS')
    Add-MsiRow 'Upgrade' @($Config.MsiUpgradeCode, $productVersion, $null, $null, 258, $null, 'NEWERPRODUCTS')
    Add-MsiRow 'LaunchCondition' @('Installed OR VersionNT64 >= 603', 'WPF Web Browser requires 64-bit Windows 10 or later.')
    Add-MsiRow 'LaunchCondition' @('Installed OR NOT NEWERPRODUCTS', 'A newer version of WPF Web Browser is already installed.')
    Add-MsiRow 'CustomAction' @('SetArpInstallLocation', 51, 'ARPINSTALLLOCATION', '[INSTALLFOLDER]', $null)

    $userContext = '(NOT ALLUSERS OR (ALLUSERS = "2" AND MSIINSTALLPERUSER = "1"))'
    $machineContext = '(ALLUSERS = "1" OR (ALLUSERS = "2" AND NOT MSIINSTALLPERUSER))'
    $conditions = @{
        RestoreInstallDirectory = "NOT INSTALLFOLDER AND WPF_PREVIOUS_INSTALLFOLDER AND $userContext"
        RestoreMachineDirectory = "NOT INSTALLFOLDER AND WPF_MACHINE_INSTALLFOLDER AND $machineContext"
        RestoreDesktopEnabled = "NOT WPF_OPTIONS_SET AND (($userContext AND WPF_USER_DESKTOP = `"1`") OR ($machineContext AND WPF_MACHINE_DESKTOP = `"1`"))"
        RestoreDesktopDisabled = "NOT WPF_OPTIONS_SET AND (($userContext AND WPF_USER_DESKTOP = `"0`") OR ($machineContext AND WPF_MACHINE_DESKTOP = `"0`"))"
        RememberDesktopEnabled = 'WPF_CREATE_DESKTOP = "1"'
        RememberDesktopDisabled = 'NOT WPF_CREATE_DESKTOP OR WPF_CREATE_DESKTOP <> "1"'
        RemoveExistingProducts = 'OLDPRODUCTS'
    }
    $execute = [ordered]@{
        FindRelatedProducts = 25; AppSearch = 50; LaunchConditions = 100; ValidateProductID = 700
        RestoreInstallDirectory = 710; RestoreMachineDirectory = 715; RestoreDesktopEnabled = 720; RestoreDesktopDisabled = 725
        CostInitialize = 800; FileCost = 900; CostFinalize = 1000; SetArpInstallLocation = 1100
        RememberDesktopEnabled = 1150; RememberDesktopDisabled = 1155; MigrateFeatureStates = 1200
        InstallValidate = 1400; InstallInitialize = 1500; RemoveExistingProducts = 1510
        ProcessComponents = 1600; UnpublishFeatures = 1800; RemoveRegistryValues = 2600
        RemoveShortcuts = 3200; RemoveFiles = 3500; RemoveFolders = 3600; CreateFolders = 3700
        InstallFiles = 4000; CreateShortcuts = 4500; WriteRegistryValues = 5000
        RegisterUser = 6000; RegisterProduct = 6100; PublishFeatures = 6300
        PublishProduct = 6400; InstallFinalize = 6600
    }
    foreach ($action in $execute.GetEnumerator()) {
        Add-MsiRow 'InstallExecuteSequence' @($action.Key, $conditions[$action.Key], $action.Value)
    }
    $conditions.InitializeMachineScope = $machineContext
    $conditions.InitializeMachineDirectory = "NOT INSTALLFOLDER AND WPF_MACHINE_PROGRAMS AND $machineContext"
    $conditions.ScopeDlg = 'NOT Installed AND UILevel = 5'
    $conditions.InstallDirDlg = 'NOT Installed AND UILevel = 5'
    $conditions.MaintenanceDlg = 'Installed AND NOT REMOVE AND NOT REINSTALL AND UILevel = 5'
    $conditions.ProgressDlg = 'UILevel = 5'
    $ui = [ordered]@{
        FindRelatedProducts = 25; AppSearch = 50; InitializeMachineScope = 60; LaunchConditions = 100
        ScopeDlg = 600; ValidateProductID = 700
        RestoreInstallDirectory = 710; RestoreMachineDirectory = 715; RestoreDesktopEnabled = 720; RestoreDesktopDisabled = 725
        InitializeMachineDirectory = 730
        CostInitialize = 800; FileCost = 900; CostFinalize = 1000
        InstallDirDlg = 1100; MaintenanceDlg = 1150; ProgressDlg = 1250; ExecuteAction = 1300
    }
    foreach ($action in $ui.GetEnumerator()) {
        Add-MsiRow 'InstallUISequence' @($action.Key, $conditions[$action.Key], $action.Value)
    }
    . "$PSScriptRoot\Msi-UserInterface.ps1"
    foreach ($action in ([ordered]@{ CostInitialize = 800; FileCost = 900; CostFinalize = 1000; InstallValidate = 1400; InstallInitialize = 1500; InstallAdminPackage = 3900; InstallFiles = 4000; InstallFinalize = 6600 }).GetEnumerator()) {
        Add-MsiRow 'AdminExecuteSequence' @($action.Key, $null, $action.Value)
    }
    foreach ($action in ([ordered]@{ CostInitialize = 800; FileCost = 900; CostFinalize = 1000; ExecuteAction = 1300 }).GetEnumerator()) {
        Add-MsiRow 'AdminUISequence' @($action.Key, $null, $action.Value)
    }

    $summary = $database.GetType().InvokeMember('SummaryInformation', [Reflection.BindingFlags]::GetProperty, $null, $database, @(20))
    try {
        $packageCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()
        foreach ($entry in (@{
            1 = 949; 2 = 'Installation Database'; 3 = $Config.DisplayName; 4 = $Config.Manufacturer
            7 = 'x64;1042'; 9 = $packageCode; 14 = 500; 15 = 2; 18 = 'WPFWeb Packaging'
        }).GetEnumerator()) {
            Set-MsiProperty $summary 'Property' @([int]$entry.Key, $entry.Value)
        }
        $null = Invoke-MsiMethod $summary 'Persist'
    }
    finally { Release-MsiObject $summary }

    $null = Invoke-MsiMethod $database 'Commit'
    $codePath = "$OutputPath.productcode.txt"
    Set-Content -LiteralPath $codePath -Value $productCode -Encoding ascii
    Write-Host "Created MSI: $OutputPath"
    Write-Host "ProductCode: $productCode"
}
finally {
    Release-MsiObject $database
    Release-MsiObject $installer
}
