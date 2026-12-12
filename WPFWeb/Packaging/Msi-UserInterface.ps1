# Dot-sourced by New-Msi.ps1. Native MSI dialogs, no external bootstrapper.
$uiSchema = @(
    'CREATE TABLE `Dialog` (`Dialog` CHAR(72) NOT NULL, `HCentering` SHORT NOT NULL, `VCentering` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Attributes` LONG, `Title` CHAR(128) LOCALIZABLE, `Control_First` CHAR(50) NOT NULL, `Control_Default` CHAR(50), `Control_Cancel` CHAR(50) PRIMARY KEY `Dialog`)',
    'CREATE TABLE `Control` (`Dialog_` CHAR(72) NOT NULL, `Control` CHAR(50) NOT NULL, `Type` CHAR(20) NOT NULL, `X` SHORT NOT NULL, `Y` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Attributes` LONG, `Property` CHAR(72), `Text` CHAR(0) LOCALIZABLE, `Control_Next` CHAR(50), `Help` CHAR(50) LOCALIZABLE PRIMARY KEY `Dialog_`, `Control`)',
    'CREATE TABLE `ControlEvent` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Event` CHAR(50) NOT NULL, `Argument` CHAR(255) NOT NULL, `Condition` CHAR(255), `Ordering` SHORT PRIMARY KEY `Dialog_`, `Control_`, `Event`, `Argument`, `Condition`)',
    'CREATE TABLE `ControlCondition` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Action` CHAR(50) NOT NULL, `Condition` CHAR(255) NOT NULL PRIMARY KEY `Dialog_`, `Control_`, `Action`, `Condition`)',
    'CREATE TABLE `RadioButton` (`Property` CHAR(72) NOT NULL, `Order` SHORT NOT NULL, `Value` CHAR(64) NOT NULL, `X` SHORT NOT NULL, `Y` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Text` CHAR(0) LOCALIZABLE, `Help` CHAR(50) LOCALIZABLE PRIMARY KEY `Property`, `Order`)',
    'CREATE TABLE `CheckBox` (`Property` CHAR(72) NOT NULL, `Value` CHAR(64) LOCALIZABLE PRIMARY KEY `Property`)',
    'CREATE TABLE `TextStyle` (`TextStyle` CHAR(72) NOT NULL, `FaceName` CHAR(32) NOT NULL, `Size` SHORT NOT NULL, `Color` LONG, `StyleBits` SHORT PRIMARY KEY `TextStyle`)',
    'CREATE TABLE `EventMapping` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Event` CHAR(50) NOT NULL, `Attribute` CHAR(50) NOT NULL PRIMARY KEY `Dialog_`, `Control_`, `Event`)',
    'CREATE TABLE `UIText` (`Key` CHAR(72) NOT NULL, `Text` CHAR(0) NOT NULL LOCALIZABLE PRIMARY KEY `Key`)',
    'CREATE TABLE `ActionText` (`Action` CHAR(72) NOT NULL, `Description` CHAR(64) LOCALIZABLE, `Template` CHAR(128) LOCALIZABLE PRIMARY KEY `Action`)'
)
foreach ($statement in $uiSchema) {
    if (-not $SkipUiSchema) { Invoke-MsiSql $statement }
    $tableName = [regex]::Match($statement, 'CREATE TABLE `([^`]+)`').Groups[1].Value
    $tableColumns[$tableName] = @([regex]::Matches($statement, '`([^`]+)` (?:CHAR\(\d+\)|SHORT|LONG|OBJECT)') | ForEach-Object { '`' + $_.Groups[1].Value + '`' })
}
Add-MsiRow 'TextStyle' @('Normal', 'Malgun Gothic', 10, 0, 0)
Add-MsiRow 'TextStyle' @('Heading', 'Malgun Gothic', 15, 0, 1)
Add-MsiRow 'CheckBox' @('WPF_CREATE_DESKTOP', '1')

function Add-UiControl($Dialog, $Name, $Type, $X, $Y, $Width, $Height, $Property, $Text, $Next = $null, $Attributes = 3) {
    Add-MsiRow 'Control' @($Dialog, $Name, $Type, $X, $Y, $Width, $Height, $Attributes, $Property, $Text, $Next, $null)
}
function Add-UiEvent($Dialog, $Control, $Event, $Argument, $Condition = '1', $Order = 1) {
    Add-MsiRow 'ControlEvent' @($Dialog, $Control, $Event, $Argument, $Condition, $Order)
}
function Add-UiDialog($Name, $Heading, $Description, $First, $Default, $Cancel, $Attributes = 3) {
    Add-MsiRow 'Dialog' @($Name, 50, 50, 410, 280, $Attributes, '[ProductName] Setup', $First, $Default, $Cancel)
    Add-UiControl $Name 'Heading' 'Text' 20 16 370 24 $null ('{\Heading}' + $Heading)
    Add-UiControl $Name 'Description' 'Text' 20 45 370 30 $null $Description
    Add-UiControl $Name 'BottomLine' 'Line' 0 237 410 1 $null $null
}

Add-UiDialog 'ScopeDlg' 'Choose who can use this app' 'Choose who will use WPF Web Browser.' 'Scope' 'Next' 'Cancel'
Add-UiControl 'ScopeDlg' 'Scope' 'RadioButtonGroup' 24 86 360 65 'WPF_SETUP_SCOPE' $null 'Next'
Add-MsiRow 'RadioButton' @('WPF_SETUP_SCOPE', 1, 'user', 0, 0, 350, 22, 'Only for me', $null)
Add-MsiRow 'RadioButton' @('WPF_SETUP_SCOPE', 2, 'machine', 0, 33, 350, 22, 'Everyone on this computer', $null)
Add-UiControl 'ScopeDlg' 'ScopeHelp' 'Text' 24 165 360 50 $null 'Only for me installs into your Programs folder. Everyone installs into Program Files and may ask for administrator approval.'
Add-UiControl 'ScopeDlg' 'Next' 'PushButton' 240 249 72 20 $null 'Next >' 'Cancel'
Add-UiControl 'ScopeDlg' 'Cancel' 'PushButton' 322 249 72 20 $null 'Cancel' 'Scope'
Add-UiEvent 'ScopeDlg' 'Next' '[ALLUSERS]' '{}' 'WPF_SETUP_SCOPE = "user"' 1
Add-UiEvent 'ScopeDlg' 'Next' '[ALLUSERS]' '1' 'WPF_SETUP_SCOPE = "machine"' 2
Add-UiEvent 'ScopeDlg' 'Next' '[MSIINSTALLPERUSER]' '1' 'WPF_SETUP_SCOPE = "user"' 3
Add-UiEvent 'ScopeDlg' 'Next' '[MSIINSTALLPERUSER]' '{}' 'WPF_SETUP_SCOPE = "machine"' 4
Add-UiEvent 'ScopeDlg' 'Next' 'EndDialog' 'Return' '1' 5
Add-UiEvent 'ScopeDlg' 'Cancel' 'EndDialog' 'Exit'

Add-UiDialog 'InstallDirDlg' 'Folder and shortcut' 'Choose the install folder and whether to add a desktop shortcut.' 'PathLabel' 'Install' 'Cancel'
Add-UiControl 'InstallDirDlg' 'PathLabel' 'Text' 24 87 360 16 $null 'Install folder' 'Path'
Add-UiControl 'InstallDirDlg' 'Path' 'PathEdit' 24 108 360 22 'INSTALLFOLDER' $null 'Browse'
Add-UiControl 'InstallDirDlg' 'Browse' 'PushButton' 302 137 82 20 $null 'Browse...' 'Desktop'
Add-UiControl 'InstallDirDlg' 'Desktop' 'CheckBox' 24 175 360 20 'WPF_CREATE_DESKTOP' 'Create a desktop shortcut' 'Install'
Add-UiControl 'InstallDirDlg' 'Install' 'PushButton' 240 249 72 20 $null 'Install' 'Cancel'
Add-UiControl 'InstallDirDlg' 'Cancel' 'PushButton' 322 249 72 20 $null 'Cancel' 'PathLabel'
Add-UiEvent 'InstallDirDlg' 'Browse' '[WPF_OLD_INSTALLFOLDER]' '[INSTALLFOLDER]'
Add-UiEvent 'InstallDirDlg' 'Browse' 'SpawnDialog' 'BrowseDlg' '1' 2
Add-UiEvent 'InstallDirDlg' 'Install' 'SetTargetPath' 'INSTALLFOLDER'
Add-UiEvent 'InstallDirDlg' 'Install' '[WPF_OPTIONS_SET]' '1' '1' 2
Add-UiEvent 'InstallDirDlg' 'Install' '[WPF_CREATE_DESKTOP]' '0' 'NOT WPF_CREATE_DESKTOP' 3
Add-UiEvent 'InstallDirDlg' 'Install' 'EndDialog' 'Return' '1' 4
Add-UiEvent 'InstallDirDlg' 'Cancel' 'EndDialog' 'Exit'

Add-MsiRow 'Dialog' @('BrowseDlg', 50, 50, 410, 310, 3, 'Choose install folder', 'Path', 'OK', 'Cancel')
Add-UiControl 'BrowseDlg' 'Combo' 'DirectoryCombo' 20 18 285 20 'INSTALLFOLDER' $null 'Up'
Add-UiControl 'BrowseDlg' 'Up' 'PushButton' 316 18 74 20 $null 'Up one level' 'List'
Add-UiControl 'BrowseDlg' 'List' 'DirectoryList' 20 48 370 178 'INSTALLFOLDER' 'Folder list' 'Path'
Add-UiControl 'BrowseDlg' 'Path' 'PathEdit' 20 238 370 22 'INSTALLFOLDER' $null 'OK'
Add-UiControl 'BrowseDlg' 'OK' 'PushButton' 232 278 74 20 $null 'OK' 'Cancel'
Add-UiControl 'BrowseDlg' 'Cancel' 'PushButton' 316 278 74 20 $null 'Cancel' 'Combo'
Add-UiEvent 'BrowseDlg' 'Up' 'DirectoryListUp' '0'
Add-UiEvent 'BrowseDlg' 'OK' 'SetTargetPath' 'INSTALLFOLDER'
Add-UiEvent 'BrowseDlg' 'OK' 'EndDialog' 'Return' '1' 2
Add-UiEvent 'BrowseDlg' 'Cancel' '[INSTALLFOLDER]' '[WPF_OLD_INSTALLFOLDER]'
Add-UiEvent 'BrowseDlg' 'Cancel' 'SetTargetPath' 'INSTALLFOLDER' '1' 2
Add-UiEvent 'BrowseDlg' 'Cancel' 'EndDialog' 'Return' '1' 3

Add-UiDialog 'MaintenanceDlg' 'Change installation' 'Repair or remove the installed WPF Web Browser.' 'Repair' 'Repair' 'Cancel'
Add-UiControl 'MaintenanceDlg' 'Repair' 'PushButton' 24 100 170 28 $null 'Repair' 'Remove'
Add-UiControl 'MaintenanceDlg' 'Remove' 'PushButton' 216 100 170 28 $null 'Remove' 'Cancel'
Add-UiControl 'MaintenanceDlg' 'Cancel' 'PushButton' 322 249 72 20 $null 'Cancel' 'Repair'
Add-UiEvent 'MaintenanceDlg' 'Repair' '[REINSTALL]' 'ALL'
Add-UiEvent 'MaintenanceDlg' 'Repair' '[REINSTALLMODE]' 'omus' '1' 2
Add-UiEvent 'MaintenanceDlg' 'Repair' 'EndDialog' 'Return' '1' 3
Add-UiEvent 'MaintenanceDlg' 'Remove' '[REMOVE]' 'ALL'
Add-UiEvent 'MaintenanceDlg' 'Remove' 'EndDialog' 'Return' '1' 2
Add-UiEvent 'MaintenanceDlg' 'Cancel' 'EndDialog' 'Exit'

Add-UiDialog 'ProgressDlg' 'Installing' 'Please wait until the operation finishes.' 'Cancel' 'Cancel' 'Cancel' 1
Add-UiControl 'ProgressDlg' 'Action' 'Text' 24 104 360 30 $null 'Preparing files.'
Add-UiControl 'ProgressDlg' 'Progress' 'ProgressBar' 24 145 360 18 $null $null
Add-UiControl 'ProgressDlg' 'Cancel' 'PushButton' 322 249 72 20 $null 'Cancel' 'Cancel'
Add-UiEvent 'ProgressDlg' 'Cancel' 'SpawnDialog' 'CancelDlg'
Add-MsiRow 'EventMapping' @('ProgressDlg', 'Progress', 'SetProgress', 'Progress')
Add-MsiRow 'EventMapping' @('ProgressDlg', 'Action', 'ActionText', 'Text')
Add-MsiRow 'EventMapping' @('ProgressDlg', 'Cancel', 'Cancel', 'Enabled')
Add-MsiRow 'Dialog' @('CancelDlg', 50, 50, 300, 120, 3, 'Cancel setup', 'No', 'No', 'No')
Add-UiControl 'CancelDlg' 'Message' 'Text' 20 20 260 34 $null 'Cancel the installation in progress?'
Add-UiControl 'CancelDlg' 'Yes' 'PushButton' 120 82 72 20 $null 'Yes' 'No'
Add-UiControl 'CancelDlg' 'No' 'PushButton' 204 82 72 20 $null 'No' 'Yes'
Add-UiEvent 'CancelDlg' 'Yes' 'EndDialog' 'Exit'
Add-UiEvent 'CancelDlg' 'No' 'EndDialog' 'Return'

foreach ($ending in @(
    @('ExitDlg', 'Finished', 'The requested operation finished.', -1),
    @('CancelledDlg', 'Cancelled', 'The installation was cancelled.', -2),
    @('FatalErrorDlg', 'Setup failed', 'Setup could not finish because of an error. Check the message and the install log.', -3)
)) {
    Add-UiDialog $ending[0] $ending[1] $ending[2] 'Finish' 'Finish' 'Finish'
    Add-UiControl $ending[0] 'Finish' 'PushButton' 322 249 72 20 $null 'Close' 'Finish'
    Add-UiEvent $ending[0] 'Finish' 'EndDialog' 'Return'
    if (-not $SkipUiSchema) { Add-MsiRow 'InstallUISequence' @($ending[0], 'UILevel = 5', [int]$ending[3]) }
}
foreach ($action in @('InstallFiles', 'CreateShortcuts', 'WriteRegistryValues', 'RemoveFiles', 'RemoveShortcuts', 'RemoveRegistryValues', 'RegisterProduct', 'PublishProduct', 'InstallFinalize')) {
    Add-MsiRow 'ActionText' @($action, 'Applying setup components.', $null)
}
