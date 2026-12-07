<#
  Task Planner: uninstall for this Windows user, without the uninstall window.

  Each person runs it as themselves (double-click Uninstall-TaskPlanner.cmd, or Intune's uninstall command with
  "Install behavior: User"). It does what Settings > Apps > Task Planner > Uninstall does:
    1. asks a running Task Planner to exit and waits for it;
    2. removes the start-at-sign-in entry (only if it points at Task Planner) and the Start menu shortcut;
    3. deletes the program folder %LOCALAPPDATA%\Programs\TaskPlanner;
    4. removes the Settings > Apps entry, but only after the program files are gone (so a failed run can be repeated);
    5. with -RemoveData only: deletes %LOCALAPPDATA%\TaskPlanner (tasks, settings, backups, logs). Without it, the data
       is kept and a later install picks it up again.
  It never touches Outlook. Appointments Task Planner already booked stay in the calendar: to remove them, use
  Settings > "Remove future Task Planner events" in the app BEFORE uninstalling. The script warns when booking was on.
  It deletes only those two known folders, and nothing outside %LOCALAPPDATA%.

  Exit codes: 0 done (or not installed); 5 run as administrator or SYSTEM; 8 Task Planner did not exit;
  9 some program files are in use (the Settings > Apps entry is kept; restart Windows and run it again).

  Code written by an AI model (Claude, Anthropic) under the owner's direction.
#>
[CmdletBinding()]
param(
    [switch]$Quiet,       # no prompts (for Intune or a script)
    [switch]$RemoveData   # also delete tasks, settings, backups and logs
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskPlanner'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$Log = New-Object System.Collections.Generic.List[string]
$script:LogFile = ''

function Say([string]$Text, [string]$Color = 'Gray') {
    if (-not $Quiet) { Write-Host $Text -ForegroundColor $Color }
    $Log.Add(('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $Text))
}

function Done([int]$Code) {
    Say "Finished with exit code $Code."
    if ($script:LogFile -and (Test-Path -LiteralPath (Split-Path -Parent $script:LogFile))) {
        try { [IO.File]::AppendAllText($script:LogFile, (($Log -join "`r`n") + "`r`n`r`n"), (New-Object Text.UTF8Encoding $false)) } catch { }
    }
    exit $Code
}

trap {
    Say "Stopped at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)" 'Red'
    Done 9
}

$localAppData = ''
foreach ($c in @($env:LOCALAPPDATA, [Environment]::GetFolderPath('LocalApplicationData'))) {
    if ($c -and (Test-Path -LiteralPath $c -PathType Container)) { $localAppData = [IO.Path]::GetFullPath($c).TrimEnd('\'); break }
}
if (-not $localAppData) { Write-Host 'The local app data folder could not be found.' -ForegroundColor Red; exit 5 }

$InstallDir = Join-Path $localAppData 'Programs\TaskPlanner'
$InstalledExe = Join-Path $InstallDir 'TaskPlanner.exe'
$DataDir = Join-Path $localAppData 'TaskPlanner'
$SettingsFile = Join-Path $DataDir 'data\settings.json'
$Shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Task Planner.lnk'
$script:LogFile = Join-Path $DataDir 'deploy-install.log'

Say 'Task Planner uninstall for this user' 'Cyan'

# ---- Per-user: must run as the person, not elevated and not as SYSTEM
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if ($identity.IsSystem -or $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Say 'This runs as administrator or SYSTEM, which would look in another account''s folders. Run it as the user (double-click Uninstall-TaskPlanner.cmd; in Intune set "Install behavior" to User).' 'Red'
    $script:LogFile = ''
    Done 5
}

# Deletes a folder only if it is exactly the expected one under %LOCALAPPDATA%.
function Remove-KnownFolder([string]$Path, [string]$MustBe) {
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($full -ine (Join-Path $localAppData $MustBe)) { throw "Unexpected folder location ($MustBe); nothing was deleted." }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}

$installed = $null
try { $installed = (Get-ItemProperty -Path $UninstallKey -ErrorAction Stop).DisplayVersion } catch { }
$hasFiles = Test-Path -LiteralPath $InstallDir
if (-not $installed -and -not $hasFiles -and -not (Test-Path -LiteralPath $Shortcut)) {
    Say 'Task Planner is not installed for this user.' 'Green'
    if ($RemoveData -and (Test-Path -LiteralPath $DataDir)) {
        $script:LogFile = ''
        Remove-KnownFolder $DataDir 'TaskPlanner'
        Say 'Deleted the leftover Task Planner data folder.' 'Green'
    }
    Done 0
}
Say "Installed: $(if ($installed) { "v$installed" } else { 'program files without a Settings > Apps entry' })"

# ---- Booked appointments stay in Outlook: say so before anything is removed
$bookingOn = $false
try {
    if (Test-Path -LiteralPath $SettingsFile) {
        $s = [IO.File]::ReadAllText($SettingsFile) | ConvertFrom-Json
        if ($s.PSObject.Properties.Name -contains 'bookingEnabled') { $bookingOn = [bool]$s.bookingEnabled }
    }
} catch { }
if ($bookingOn) {
    Say 'Booking was on: appointments Task Planner booked stay in Outlook after uninstall. To remove the future ones first, open Task Planner > Settings > "Remove future Task Planner events".' 'Yellow'
    if (-not $Quiet) {
        $answer = Read-Host 'Uninstall anyway? (Y/N)'
        if ($answer -notmatch '^(y|yes)$') { Say 'Nothing was changed.'; Done 0 }
    }
}

# ---- 1. Ask a running Task Planner to exit (the same request the installer makes)
$ev = $null
if ([Threading.EventWaitHandle]::TryOpenExisting('Local\TaskPlanner.Exit', [ref]$ev)) {
    try { [void]$ev.Set() } finally { $ev.Dispose() }
    Say 'Asked the running Task Planner to exit.'
}
$deadline = (Get-Date).AddSeconds(30)
do {
    $running = @(Get-Process -Name TaskPlanner -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -and ([IO.Path]::GetFullPath($_.Path) -ieq $InstalledExe) } catch { $false } })
    if ($running.Count -eq 0) { break }
    Start-Sleep -Milliseconds 300
} while ((Get-Date) -lt $deadline)
if ($running.Count -gt 0) {
    Say 'Task Planner did not exit. Exit it from its tray icon, then run this again. Nothing was removed.' 'Red'
    Done 8
}

# ---- 2. Start-at-sign-in entry (only Task Planner's own value) and the Start menu shortcut
try {
    $run = (Get-ItemProperty -Path $RunKey -Name 'TaskPlanner' -ErrorAction Stop).TaskPlanner
    if ($run -and $run.IndexOf($InstalledExe, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Remove-ItemProperty -Path $RunKey -Name 'TaskPlanner'
        Say 'Removed the start-at-sign-in entry.'
    }
} catch { }
if (Test-Path -LiteralPath $Shortcut) { Remove-Item -LiteralPath $Shortcut -Force; Say 'Removed the Start menu shortcut.' }

# ---- 3. Program files
try {
    Remove-KnownFolder $InstallDir 'Programs\TaskPlanner'
} catch {
    Say "Some program files could not be deleted ($($_.Exception.Message)). The Settings > Apps entry is kept: restart Windows and run this again." 'Red'
    Done 9
}
if (Test-Path -LiteralPath $InstallDir) {
    Say 'Some program files are still in use. The Settings > Apps entry is kept: restart Windows and run this again.' 'Red'
    Done 9
}
Say 'Deleted the program files.'

# ---- 4. Settings > Apps entry
if (Test-Path -LiteralPath $UninstallKey) { Remove-Item -LiteralPath $UninstallKey -Recurse -Force; Say 'Removed the Settings > Apps entry.' }

# ---- 5. Data, only when asked
if ($RemoveData) {
    $script:LogFile = ''  # the log lives in the folder being deleted
    Remove-KnownFolder $DataDir 'TaskPlanner'
    Say 'Deleted the data folder (tasks, settings, backups, logs).' 'Green'
} else {
    Say "Kept the data folder (%LOCALAPPDATA%\TaskPlanner): a later install picks it up again. Run with -RemoveData to delete it." 'Green'
}

Say 'Task Planner is uninstalled.' 'Green'
Done 0
