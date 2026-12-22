# Removes the MathcadVCS that install.ps1 installed: the program folder, its start-with-Windows entry and its entry in
# the installed apps list. Version history, settings and the log are kept unless you choose to delete them.
#   (no switches)    asks what to do, in message boxes (this is what the installed apps list runs)
#   -Quiet           asks nothing and keeps the history
#   -DeleteHistory   deletes the history too; still asks first unless combined with -Quiet
param([switch]$Quiet, [switch]$DeleteHistory)
$ErrorActionPreference = 'Stop'
$dest  = Join-Path $env:LOCALAPPDATA 'Programs\MathcadVCS'
$exe   = Join-Path $dest 'MathcadVCS.exe'
# Today's data folder, and the one older builds used, whose data is copied over but not deleted.
$data  = @((Join-Path $env:USERPROFILE 'XmcdHistory'), (Join-Path $env:LOCALAPPDATA 'MathcadVCS') | Where-Object { Test-Path $_ })
$run   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MathcadVCS'

function Show-Box([string]$text, [string]$buttons, [string]$icon, [string]$default = 'Button1') {
    Add-Type -AssemblyName System.Windows.Forms
    $owner = New-Object System.Windows.Forms.Form -Property @{ TopMost = $true } # keeps the box in front
    try { [string][System.Windows.Forms.MessageBox]::Show($owner, $text, 'Uninstall MathcadVCS', $buttons, $icon, $default) }
    finally { $owner.Dispose() }
}

try {
    # A history folder chosen in Settings can be anywhere, so one outside the data folder is reported but never deleted.
    $custom = ''
    $settings = $data | ForEach-Object { Join-Path $_ 'settings.json' } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($settings) {
        try { $custom = [string](Get-Content $settings -Raw -Encoding UTF8 | ConvertFrom-Json).HistoryDir } catch { }
    }
    if ($custom -and ($data | Where-Object { "$custom\".StartsWith("$_\", 'OrdinalIgnoreCase') })) { $custom = '' } # inside a data folder: goes with it
    $where = $data -join ' and '
    $customNote = if ($custom) { "`n`nYour history folder $custom is never deleted; remove it yourself if you don't want it." } else { '' }

    if (-not $Quiet) {
        if ((Show-Box "Remove MathcadVCS from this computer?`n`nYour worksheets are not affected." 'OKCancel' 'Question') -ne 'OK') { return }
        if ($data) {
            $answer = Show-Box ("Keep your version history and settings?`n`n" +
                "Yes: keep them in $where. Installing again picks them up.`n" +
                "No: delete them permanently. This can't be undone.$customNote") 'YesNoCancel' 'Warning' $(if ($DeleteHistory) { 'Button2' } else { 'Button1' })
            if ($answer -eq 'Cancel') { return }
            $DeleteHistory = $answer -eq 'No'
        }
    }

    Get-Process MathcadVCS -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object {
        Write-Host "Stopping MathcadVCS (PID $($_.Id))"
        $_ | Stop-Process -Force
        $_.WaitForExit()
    }

    # Leave a start entry that points at some other copy, such as a development build.
    $value = (Get-ItemProperty $run -ErrorAction SilentlyContinue).MathcadVCS
    if ($value -and $value.Trim('"') -eq $exe) { Remove-ItemProperty $run MathcadVCS }

    # This script may be running from the folder it deletes; PowerShell has already read it, but must not sit in there.
    Set-Location $env:SystemRoot
    [Environment]::CurrentDirectory = $env:SystemRoot
    if (Test-Path $dest) {
        # This script goes last, so a failed uninstall can be run again from the apps list.
        Get-ChildItem $dest -Force | Where-Object { $_.Name -ne 'uninstall.ps1' } | Remove-Item -Recurse -Force
        Remove-Item $dest -Recurse -Force
    }
    $deleted = $DeleteHistory -and $data
    if ($deleted) { $data | Remove-Item -Recurse -Force }
    if (Test-Path $entry) { Remove-Item $entry -Recurse }

    $kept = if ($deleted) { 'Your version history and settings were deleted.' }
            elseif ($data) { "Your version history and settings are still in $where." }
            else { 'There was no version history to keep.' }
    if ($custom) { $kept += " Your history folder $custom was left alone." }
    Write-Host "MathcadVCS was removed. $kept"
    if (-not $Quiet) { Show-Box "MathcadVCS was removed.`n`n$kept" 'OK' 'Information' | Out-Null }
}
catch {
    if (-not $Quiet) { Show-Box "MathcadVCS could not be removed completely:`n`n$($_.Exception.Message)" 'OK' 'Error' | Out-Null }
    throw
}
