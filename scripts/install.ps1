# Builds MathcadVCS (Release), installs it to %LOCALAPPDATA%\Programs\MathcadVCS, registers it to start with
# Windows (HKCU Run, the same entry the tray menu's "Start with Windows" toggles) and starts it.
# Also adds MathcadVCS to Windows' list of installed apps, whose Uninstall button runs uninstall.ps1.
# Rerun after pulling changes to update. Version history in %USERPROFILE%\XmcdHistory is not touched;
# history from older builds, in %LOCALAPPDATA%\MathcadVCS, is copied there when the app starts.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $env:LOCALAPPDATA 'Programs\MathcadVCS'
$exe  = Join-Path $dest 'MathcadVCS.exe'

Get-Process MathcadVCS -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object {
    Write-Host "Stopping running MathcadVCS (PID $($_.Id)) to update it"
    $_ | Stop-Process -Force
    $_.WaitForExit()
}

dotnet publish (Join-Path $repo 'src\MathcadVCS.App\MathcadVCS.App.csproj') -c Release -o $dest --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'MathcadVCS' -Value "`"$exe`""
Write-Host "Registered to start with Windows: $exe"

# Entry in Settings > Apps > Installed apps. Uninstalling from there asks before touching version history.
Copy-Item (Join-Path $PSScriptRoot 'uninstall.ps1') $dest -Force
$uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $dest 'uninstall.ps1')`""
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MathcadVCS'
$sizeKB = [int]((Get-ChildItem $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
if (-not (Test-Path $entry)) { New-Item $entry | Out-Null }
Set-ItemProperty $entry DisplayName 'MathcadVCS'
Set-ItemProperty $entry DisplayVersion (Get-Item $exe).VersionInfo.FileVersion
Set-ItemProperty $entry DisplayIcon $exe
Set-ItemProperty $entry InstallLocation $dest
Set-ItemProperty $entry InstallDate (Get-Date -Format yyyyMMdd)
Set-ItemProperty $entry UninstallString $uninstall
Set-ItemProperty $entry QuietUninstallString "$uninstall -Quiet"
Set-ItemProperty $entry EstimatedSize $sizeKB -Type DWord
Set-ItemProperty $entry NoModify 1 -Type DWord
Set-ItemProperty $entry NoRepair 1 -Type DWord
Write-Host 'Added to the installed apps list'

# Run with the normal data folder, even if a test session set MATHCADVCS_DATA in this shell.
Remove-Item Env:MATHCADVCS_DATA -ErrorAction SilentlyContinue
Start-Process -FilePath $exe -WorkingDirectory $dest
Start-Sleep -Seconds 3
$data = Join-Path $env:USERPROFILE 'XmcdHistory'
if (-not (Test-Path $data)) { $data = Join-Path $env:LOCALAPPDATA 'MathcadVCS' } # not moved (yet)
$p = Get-Process MathcadVCS -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($p) { Write-Host "MathcadVCS is running (PID $($p.Id)). History: $data" }
else { Write-Warning "MathcadVCS did not stay running; see $(Join-Path $data 'log.txt')" }
