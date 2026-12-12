# Sets the Title in an .msi's summary information, the line Explorer shows when you hover over the
# file. WiX always writes "Installation Database" there and has no setting for it, so
# build-installer.bat calls this once the installer is built, to put the version in it.
param(
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][string]$Title
)

$flags = [Reflection.BindingFlags]
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = [System.__ComObject].InvokeMember("OpenDatabase", $flags::InvokeMethod, $null, $installer, @([string](Resolve-Path $Msi).Path, [int]1))
$summary = [System.__ComObject].InvokeMember("SummaryInformation", $flags::GetProperty, $null, $database, @([int]1))
[System.__ComObject].InvokeMember("Property", $flags::SetProperty, $null, $summary, @([int]2, [string]$Title))
[System.__ComObject].InvokeMember("Persist", $flags::InvokeMethod, $null, $summary, $null)
[System.__ComObject].InvokeMember("Commit", $flags::InvokeMethod, $null, $database, $null)
