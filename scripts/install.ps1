# Builds MathcadVCS (Release), installs it to %LOCALAPPDATA%\Programs\MathcadVCS, registers it to start with
# Windows (HKCU Run, the same entry the tray menu's "Start with Windows" toggles) and starts it.
# Rerun after pulling changes to update. Version history in %LOCALAPPDATA%\MathcadVCS is not touched.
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

# Run with the normal data folder, even if a test session set MATHCADVCS_DATA in this shell.
Remove-Item Env:MATHCADVCS_DATA -ErrorAction SilentlyContinue
Start-Process -FilePath $exe -WorkingDirectory $dest
Start-Sleep -Seconds 3
$p = Get-Process MathcadVCS -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if ($p) { Write-Host "MathcadVCS is running (PID $($p.Id)). History: $(Join-Path $env:LOCALAPPDATA 'MathcadVCS')" }
else { Write-Warning "MathcadVCS did not stay running; see $(Join-Path $env:LOCALAPPDATA 'MathcadVCS\log.txt')" }
