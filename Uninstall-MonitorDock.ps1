[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $root 'dist'
$installDir = Join-Path $env:LOCALAPPDATA 'MonitorDock'

$mdockPath = Join-Path $installDir 'mdock.exe'
if (Test-Path $mdockPath) {
    try { & $mdockPath quit | Out-Null } catch { }
    Start-Sleep -Milliseconds 500
}
Get-Process -Name 'MonitorDock' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'MonitorDock.lnk'
$startMenuDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'MonitorDock'

if (Test-Path $desktopLink) { Remove-Item $desktopLink -Force }
if (Test-Path $startMenuDir) { Remove-Item $startMenuDir -Recurse -Force }

$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Get-ItemProperty -Path $runKey -Name 'MonitorDock' -ErrorAction SilentlyContinue) {
    Remove-ItemProperty -Path $runKey -Name 'MonitorDock' -Force
}

$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = ($userPath -split ';') | Where-Object {
    $_ -and ($_.TrimEnd('\') -ne $distDir.TrimEnd('\')) -and ($_.TrimEnd('\') -ne $installDir.TrimEnd('\'))
}
[Environment]::SetEnvironmentVariable('Path', ($parts -join ';'), 'User')

if (Test-Path $installDir) {
    Remove-Item $installDir -Recurse -Force
}

Write-Host "MonitorDock uninstalled: removed $installDir, shortcuts, startup entry, and PATH entry." -ForegroundColor Green
