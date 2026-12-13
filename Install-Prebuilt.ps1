<#
.SYNOPSIS
    MonitorDock v0.1.0 - Prebuilt Self-Contained Windows x64 Installer (No .NET SDK Required)
#>

$ErrorActionPreference = 'Stop'
$sourceDir = $PSScriptRoot.TrimEnd('\')
$installDir = Join-Path $env:LOCALAPPDATA 'MonitorDock'

Write-Host "============================================================" -ForegroundColor Cyan
Write-Host "  MonitorDock v0.1.0 - Prebuilt Windows Installer" -ForegroundColor Cyan
Write-Host "============================================================" -ForegroundColor Cyan
Write-Host ""

$sourceExe = Join-Path $sourceDir 'MonitorDock.exe'
if (-not (Test-Path $sourceExe)) {
    Write-Host "[ERROR] MonitorDock.exe was not found in: $sourceDir" -ForegroundColor Red
    Write-Host "If you cloned the source repo, run Install-MonitorDock.ps1 instead (requires .NET 10 SDK)," -ForegroundColor Yellow
    Write-Host "or download the prebuilt MonitorDock-v0.1.0-win64.rar from GitHub Releases." -ForegroundColor Yellow
    exit 1
}

# Stop any running MonitorDock instance cleanly before replacing files
$running = Get-Process -Name 'MonitorDock' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running MonitorDock instance..." -ForegroundColor Yellow
    $existingMdock = Join-Path $installDir 'mdock.exe'
    if (-not (Test-Path $existingMdock)) { $existingMdock = Join-Path $sourceDir 'mdock.exe' }
    if (Test-Path $existingMdock) {
        try { & $existingMdock quit | Out-Null } catch { }
    }
    Start-Sleep -Milliseconds 700
    Get-Process -Name 'MonitorDock' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}

if ($sourceDir.ToLowerInvariant() -ne $installDir.ToLowerInvariant()) {
    Write-Host "Installing MonitorDock to $installDir ..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null
    $rcArgs = @(
        $sourceDir, $installDir,
        "/E", "/NFL", "/NDL", "/NJH", "/NJS", "/NC", "/NS",
        "/XF", "Install.bat", "Install-Prebuilt.ps1", "README.md", "*.pdb"
    )
    & robocopy @rcArgs | Out-Null
    if ($LASTEXITCODE -ge 8) {
        throw "robocopy failed with exit code $LASTEXITCODE"
    }
}

$exePath = Join-Path $installDir 'MonitorDock.exe'
if (-not (Test-Path $exePath)) { throw "MonitorDock.exe not found at $exePath" }

# Create Desktop & Start Menu shortcuts
$wsh = New-Object -ComObject WScript.Shell
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) 'MonitorDock.lnk'
$startMenuDir = Join-Path ([Environment]::GetFolderPath('Programs')) 'MonitorDock'
New-Item -ItemType Directory -Path $startMenuDir -Force | Out-Null
$startMenuLink = Join-Path $startMenuDir 'MonitorDock.lnk'

foreach ($linkPath in @($desktopLink, $startMenuLink)) {
    $sc = $wsh.CreateShortcut($linkPath)
    $sc.TargetPath = $exePath
    $sc.WorkingDirectory = $installDir
    $sc.IconLocation = "$exePath,0"
    $sc.Description = 'MonitorDock — Monitor Brightness, Night Mode & Display Controller'
    $sc.Save()
}
Write-Host "Created Desktop and Start Menu shortcuts." -ForegroundColor Green

# Add install folder to User PATH for mdock.exe
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = @()
if ($userPath) {
    $parts = $userPath -split ';' | Where-Object { $_ -and $_.Trim() -ne '' }
}
$alreadyInPath = $parts | Where-Object { $_.TrimEnd('\').ToLowerInvariant() -eq $installDir.ToLowerInvariant() }
if (-not $alreadyInPath) {
    $newPath = (@($parts) + $installDir) -join ';'
    [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
    Write-Host "Added $installDir to User PATH (open a new terminal to run 'mdock')." -ForegroundColor Green
} else {
    Write-Host "$installDir is already in User PATH." -ForegroundColor Gray
}

# Register Windows Startup (--minimized) unless an elevated Scheduled Task handles it
$elevatedTask = Get-ScheduledTask -TaskName 'MonitorDock' -ErrorAction SilentlyContinue
if ($elevatedTask) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (Test-Path $runKey) { Remove-ItemProperty -Path $runKey -Name 'MonitorDock' -ErrorAction SilentlyContinue }
    Write-Host "Elevated Scheduled Task 'MonitorDock' already handles zero-UAC startup." -ForegroundColor Green
} else {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    New-Item -Path $runKey -Force | Out-Null
    Set-ItemProperty -Path $runKey -Name 'MonitorDock' -Value "`"$exePath`" --minimized"
    Write-Host "Registered MonitorDock in Windows Startup (--minimized)." -ForegroundColor Green
}

# Launch MonitorDock in tray & promote tray icon
if ($elevatedTask) {
    Start-ScheduledTask -TaskName 'MonitorDock'
    Write-Host "Launched MonitorDock via Scheduled Task." -ForegroundColor Green
} else {
    Start-Process -FilePath $exePath -ArgumentList '--minimized' -WorkingDirectory $installDir
    Write-Host "Launched MonitorDock in taskbar tray (--minimized)." -ForegroundColor Green
}

$notifyRoot = 'HKCU:\Control Panel\NotifyIconSettings'
for ($attempt = 0; $attempt -lt 13; $attempt++) {
    Start-Sleep -Milliseconds 400
    if (Test-Path $notifyRoot) {
        $matches = Get-ChildItem $notifyRoot -ErrorAction SilentlyContinue | Where-Object {
            $p = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
            $p.ExecutablePath -like '*MonitorDock.exe'
        }
        if ($matches) {
            foreach ($m in $matches) {
                Set-ItemProperty -Path $m.PSPath -Name 'IsPromoted' -Value 1 -Type DWord
            }
            Write-Host "Promoted MonitorDock tray icon onto the visible taskbar." -ForegroundColor Green
            break
        }
    }
}

Write-Host ""
Write-Host "Install complete! MonitorDock installed to $installDir" -ForegroundColor Cyan
