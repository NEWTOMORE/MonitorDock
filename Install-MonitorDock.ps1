[CmdletBinding()]
param(
    [switch]$Startup,
    [switch]$AddToPath,
    [switch]$LaunchNow,
    [bool]$PinTray = $true
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $root 'dist'
$installDir = Join-Path $env:LOCALAPPDATA 'MonitorDock'

# Stop any running MonitorDock instance cleanly before replacing files
$running = Get-Process -Name 'MonitorDock' -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running MonitorDock instance..." -ForegroundColor Yellow
    $existingMdock = Join-Path $installDir 'mdock.exe'
    if (-not (Test-Path $existingMdock)) { $existingMdock = Join-Path $distDir 'mdock.exe' }
    if (Test-Path $existingMdock) {
        try { & $existingMdock quit | Out-Null } catch { }
    }
    Start-Sleep -Milliseconds 700
    Get-Process -Name 'MonitorDock' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 300
}

foreach ($targetDir in @($installDir, $distDir)) {
    Write-Host "Publishing MonitorDock to $targetDir ..." -ForegroundColor Cyan
    dotnet publish (Join-Path $root 'src\MonitorDock\MonitorDock.csproj') -c Release -o $targetDir --no-self-contained --nologo
    if ($LASTEXITCODE -ne 0) { throw "Failed to publish MonitorDock to $targetDir." }

    dotnet publish (Join-Path $root 'src\MonitorDock.Cli\MonitorDock.Cli.csproj') -c Release -o $targetDir --no-self-contained --nologo
    if ($LASTEXITCODE -ne 0) { throw "Failed to publish MonitorDock.Cli (mdock) to $targetDir." }

    $setupScript = Join-Path $root 'Setup-FullSensors.ps1'
    if (Test-Path $setupScript) {
        Copy-Item -Path $setupScript -Destination (Join-Path $targetDir 'Setup-FullSensors.ps1') -Force
    }
}

$exePath = Join-Path $installDir 'MonitorDock.exe'
if (-not (Test-Path $exePath)) { throw "MonitorDock.exe not found at $exePath" }

# Create Start Menu & Desktop shortcuts pointing to permanent install location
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
Write-Host "Created Desktop and Start Menu shortcuts pointing to $exePath." -ForegroundColor Green

if ($Startup) {
    $elevatedTask = Get-ScheduledTask -TaskName 'MonitorDock' -ErrorAction SilentlyContinue
    if ($elevatedTask) {
        $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        if (Test-Path $runKey) { Remove-ItemProperty -Path $runKey -Name 'MonitorDock' -ErrorAction SilentlyContinue }
        Write-Host "Elevated Scheduled Task 'MonitorDock' already handles zero-UAC startup." -ForegroundColor Green
    } else {
        $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
        New-Item -Path $runKey -Force | Out-Null
        Set-ItemProperty -Path $runKey -Name 'MonitorDock' -Value "`"$exePath`" --minimized"
        Write-Host "Registered MonitorDock in Windows Startup (HKCU Run, --minimized)." -ForegroundColor Green
    }
}

if ($AddToPath) {
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    $parts = ($userPath -split ';') | Where-Object {
        $_ -and $_.Trim() -ne '' -and ($_.TrimEnd('\') -ne $distDir.TrimEnd('\'))
    }
    if ($parts -notcontains $installDir) {
        $newPath = ($parts + $installDir) -join ';'
        [Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
        Write-Host "Added $installDir to User PATH (open a new terminal to run 'mdock')." -ForegroundColor Green
    } else {
        Write-Host "$installDir is already in User PATH." -ForegroundColor Yellow
    }
}

if ($LaunchNow) {
    $elevatedTask = Get-ScheduledTask -TaskName 'MonitorDock' -ErrorAction SilentlyContinue
    if ($elevatedTask) {
        Start-ScheduledTask -TaskName 'MonitorDock'
        Write-Host "Launched elevated MonitorDock Scheduled Task in taskbar tray." -ForegroundColor Green
    } else {
        Start-Process -FilePath $exePath -ArgumentList '--minimized' -WorkingDirectory $installDir
        Write-Host "Launched MonitorDock in taskbar tray (--minimized)." -ForegroundColor Green
    }

    if ($PinTray) {
        $notifyRoot = 'HKCU:\Control Panel\NotifyIconSettings'
        $promoted = $false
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
                    $promoted = $true
                    break
                }
            }
        }
        if ($promoted) {
            Write-Host "Promoted MonitorDock tray icon onto the visible taskbar (IsPromoted = 1)." -ForegroundColor Green
        } else {
            Write-Host "MonitorDock will auto-promote its tray icon on first interactive desktop launch." -ForegroundColor Gray
        }
    }
}

Write-Host "Install complete! Installed permanently at $installDir" -ForegroundColor Cyan
