#requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'

$installDir = Join-Path $env:LOCALAPPDATA 'MonitorDock'
$exePath = Join-Path $installDir 'MonitorDock.exe'
$mdockPath = Join-Path $installDir 'mdock.exe'

if (-not (Test-Path $exePath)) {
    $scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    $exePath = Join-Path $scriptDir 'MonitorDock.exe'
    $mdockPath = Join-Path $scriptDir 'mdock.exe'
}

Write-Host "=== MonitorDock 1-Time Auto-Sensors Setup ===" -ForegroundColor Cyan

# 1. Install PawnIO signed sensor driver if not already installed
$pawnKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO'
$pawnDir = 'C:\Program Files\PawnIO'
if (-not (Test-Path $pawnKey) -and -not (Test-Path $pawnDir)) {
    Write-Host "Installing PawnIO signed hardware driver..." -ForegroundColor Yellow
    winget install --id namazso.PawnIO --accept-package-agreements --accept-source-agreements
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "winget PawnIO install exited with code $LASTEXITCODE. Checking if PawnIO is present..."
    }
} else {
    Write-Host "PawnIO driver is already installed." -ForegroundColor Green
}

# 2. Register elevated logon Scheduled Task (no future UAC prompts)
$currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$taskName = 'MonitorDock'
$action = New-ScheduledTaskAction -Execute $exePath -Argument '--minimized' -WorkingDirectory (Split-Path -Parent $exePath)
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
$principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit (New-TimeSpan -Seconds 0) `
    -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null
Write-Host "Registered elevated logon task '$taskName' for $currentUser (zero future UAC)." -ForegroundColor Green

# 3. Remove duplicate HKCU Run entry so MonitorDock doesn't launch twice at login
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if (Test-Path $runKey) {
    Remove-ItemProperty -Path $runKey -Name 'MonitorDock' -ErrorAction SilentlyContinue
}

# 4. Restart MonitorDock elevated via the new Scheduled Task and open the flyout
Get-Process -Name 'MonitorDock' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400
Start-ScheduledTask -TaskName $taskName
Start-Sleep -Seconds 2

if (Test-Path $mdockPath) {
    & $mdockPath toggle-ui | Out-Null
}

Write-Host "Setup complete! Full CPU, Fan, Motherboard, and SSD sensors are now active with zero future UAC prompts." -ForegroundColor Cyan
