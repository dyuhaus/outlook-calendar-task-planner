<#
  Task Planner v@@VERSION@@: install for one user, already set up for the organization's app registration.

  Made by Make-TaskPlannerDeployment on @@PACKAGED_ON@@. Each person runs it as themselves (double-click
  Install-TaskPlanner.cmd, or Intune with "Install behavior: User"). It:
    1. checks the installer's SHA-256 against the hash built into this script;
    2. installs or updates Task Planner for this Windows user only (no administrator rights), unless the same or a
       newer version is already installed;
    3. fills in the Directory (tenant) ID and Application (client) ID, so the first-run setup screen is skipped and the
       person only signs in with their own work account. It writes nothing else: no account, sign-in, token, task or
       setting of anyone else is in this package. A Task Planner already set up is left as it is;
    4. starts Task Planner (not with -Quiet or -NoLaunch).
  It writes a short log, with no IDs, names or addresses, to %LOCALAPPDATA%\TaskPlanner\deploy-install.log.

  Exit codes: 0 done; 5 cannot run here (run as administrator or SYSTEM, installer missing or hash wrong);
  6 the existing settings file could not be read or was written by a newer version (left unchanged);
  7 Task Planner is already set up for a different app registration (left unchanged); 8 install or update failed.

  The two IDs are identifiers, not secrets: a desktop (public client) app registration has no secret.
  Code written by an AI model (Claude, Anthropic) under the owner's direction.
#>
[CmdletBinding()]
param(
    [switch]$Quiet,      # no prompts and do not start the app (for Intune or a login script)
    [switch]$NoLaunch,   # do not start the app at the end
    [switch]$CheckOnly,  # check the package only (hash and IDs); change nothing on this PC
    [string]$SettingsTest = '',  # used by Make-TaskPlannerDeployment: fill in the IDs in this file only, nothing else
    [string]$PackageFolder = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$Version = '@@VERSION@@'
$ExpectedSha256 = '@@SHA256@@'
$TenantId = '@@TENANT_ID@@'
$ClientId = '@@CLIENT_ID@@'
$ExeName = "TaskPlanner-v$Version.exe"
$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskPlanner'
$Log = New-Object System.Collections.Generic.List[string]

function Say([string]$Text, [string]$Color = 'Gray') {
    if (-not $Quiet) { Write-Host $Text -ForegroundColor $Color }
    $Log.Add(('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $Text))
}

function Mask([string]$Id) { if ($Id.Length -le 4) { return '****' } return '****' + $Id.Substring($Id.Length - 4) }

$script:LogFile = ''
function Done([int]$Code) {
    Say "Finished with exit code $Code."
    if ($script:LogFile) {
        try {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $script:LogFile) | Out-Null
            [IO.File]::AppendAllText($script:LogFile, (($Log -join "`r`n") + "`r`n`r`n"), (New-Object Text.UTF8Encoding $false))
        } catch { }
    }
    exit $Code
}

trap {
    Say "Stopped at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)" 'Red'
    Done 8
}

function First-Folder([string[]]$Candidates) {
    foreach ($c in $Candidates) {
        if (-not [string]::IsNullOrWhiteSpace($c)) {
            try { if (Test-Path -LiteralPath $c -PathType Container) { return $c } } catch { }
        }
    }
    return ''
}

function Test-Guid([string]$Value) {
    $g = [Guid]::Empty
    return [Guid]::TryParse($Value, [ref]$g) -and $g -ne [Guid]::Empty -and $g.ToString('D') -eq $Value
}

$scriptPath = ''
try { $scriptPath = $MyInvocation.MyCommand.Path } catch { }
$PackageFolder = First-Folder @($PackageFolder, $PSScriptRoot, $(if ($scriptPath) { Split-Path -Parent $scriptPath } else { '' }), (Get-Location).Path)
$localAppData = First-Folder @($env:LOCALAPPDATA, [Environment]::GetFolderPath('LocalApplicationData'))

Say "Task Planner v$Version setup for this user" 'Cyan'
Say ("App registration: tenant {0}, client {1}" -f (Mask $TenantId), (Mask $ClientId))

# The IDs were checked when the package was made; check them again so a hand-edited copy cannot write junk.
if (-not (Test-Guid $TenantId) -or -not (Test-Guid $ClientId)) {
    Say 'This package does not hold valid app registration IDs. Make it again with Make-TaskPlannerDeployment.' 'Red'
    Done 5
}

# ---- Installer hash (also in -CheckOnly)
$exe = if ($PackageFolder) { Join-Path $PackageFolder $ExeName } else { '' }
if (-not $exe -or -not (Test-Path -LiteralPath $exe)) {
    Say "$ExeName is not next to this script. Extract the whole ZIP into one folder first." 'Red'
    Done 5
}
try { Unblock-File -LiteralPath $exe -ErrorAction SilentlyContinue } catch { }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
if ($hash -ne $ExpectedSha256) {
    Say "Installer SHA-256 $hash does not match $ExpectedSha256. Nothing was installed." 'Red'
    Done 5
}
Say "Installer hash matches the release (SHA-256 $hash)." 'Green'

if ($CheckOnly) {
    Say 'Check only: the package is complete and its IDs are valid. Nothing on this PC was changed.' 'Green'
    exit 0
}

if (-not $localAppData) {
    Say 'The local app data folder could not be found.' 'Red'
    Done 5
}
$script:LogFile = Join-Path $localAppData 'TaskPlanner\deploy-install.log'

# ---- Per-user install: must run as the person, not elevated and not as SYSTEM
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
if ($identity.IsSystem -or $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Say 'This runs as administrator or SYSTEM. Task Planner installs for one Windows user: run it as that user (double-click Install-TaskPlanner.cmd; in Intune set "Install behavior" to User).' 'Red'
    $script:LogFile = ''  # do not write into the administrator's profile
    Done 5
}

$InstallDir = Join-Path $localAppData 'Programs\TaskPlanner'
$InstalledExe = Join-Path $InstallDir 'TaskPlanner.exe'
$SettingsFile = Join-Path $localAppData 'TaskPlanner\data\settings.json'

function Installed-Version {
    try { return (Get-ItemProperty -Path $UninstallKey -ErrorAction Stop).DisplayVersion } catch { return $null }
}

function Stop-TaskPlanner {
    # The same request the installer makes: set the app's exit event, then wait for the process to end.
    $ev = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting('Local\TaskPlanner.Exit', [ref]$ev)) {
        try { [void]$ev.Set() } finally { $ev.Dispose() }
        Say 'Asked the running Task Planner to exit.'
    }
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        $running = @(Get-Process -Name TaskPlanner -ErrorAction SilentlyContinue | Where-Object {
            try { $_.Path -and ([IO.Path]::GetFullPath($_.Path) -ieq [IO.Path]::GetFullPath($InstalledExe)) } catch { $false } })
        if ($running.Count -eq 0) { return $true }
        Start-Sleep -Milliseconds 300
    }
    return $false
}

# Fills in the app registration IDs in one settings file. Never replaces IDs that are already there. Returns 0 (done or
# already set up), 6 (unreadable, newer or unexpected layout: left unchanged), 7 (set up for a different registration:
# left unchanged) or 8 (Task Planner did not exit). $CanStop = $false in -SettingsTest, which must not touch the app.
function Set-RegistrationIds([string]$SettingsFile, [bool]$CanStop) {
    $seed = "{`r`n  `"formatVersion`": 1,`r`n  `"tenantId`": `"$TenantId`",`r`n  `"clientId`": `"$ClientId`"`r`n}`r`n"
    $utf8 = New-Object Text.UTF8Encoding $false

    if (-not (Test-Path -LiteralPath $SettingsFile)) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $SettingsFile) | Out-Null
        [IO.File]::WriteAllText($SettingsFile, $seed, $utf8)
        Say 'Set up Task Planner with the app registration IDs (new settings file).' 'Green'
        return 0
    }

    $text = [IO.File]::ReadAllText($SettingsFile)
    $current = $null
    try { $current = $text | ConvertFrom-Json } catch { }
    if ($null -eq $current -or -not ($current.PSObject.Properties.Name -contains 'formatVersion')) {
        Say 'The existing settings file could not be read; it was left unchanged. Open Task Planner and use its setup screen.' 'Red'
        return 6
    }
    if ([int]$current.formatVersion -gt 1) {
        Say 'The existing settings were written by a newer Task Planner; they were left unchanged.' 'Red'
        return 6
    }
    $t = if ($current.PSObject.Properties.Name -contains 'tenantId') { [string]$current.tenantId } else { '' }
    $c = if ($current.PSObject.Properties.Name -contains 'clientId') { [string]$current.clientId } else { '' }
    if ($t -and $c) {
        if ($t -ieq $TenantId -and $c -ieq $ClientId) {
            Say 'Task Planner is already set up with these app registration IDs.' 'Green'
            return 0
        }
        Say 'Task Planner on this PC is already set up for a different app registration; it was left unchanged.' 'Yellow'
        return 7
    }

    # Settings exist without IDs (the app was opened before it was set up). Add only the two IDs and keep every other
    # byte, rather than rewrite the whole file.
    $new = $text
    foreach ($pair in @(@('tenantId', $TenantId, $t), @('clientId', $ClientId, $c))) {
        $key = $pair[0]; $value = $pair[1]; $had = $pair[2]
        if ($had -ieq $value) { continue }
        if ($had) {
            Say 'Task Planner on this PC is already set up for a different app registration; it was left unchanged.' 'Yellow'
            return 7
        }
        $count = ([regex]::Matches($new, ('"' + $key + '"\s*:'), 'IgnoreCase')).Count
        $emptyPattern = '"' + $key + '"\s*:\s*(null|"")'
        if ($count -eq 0) {
            $new = ([regex]'\{').Replace($new, "{`r`n  `"$key`": `"$value`",", 1)
        } elseif ($count -eq 1 -and [regex]::IsMatch($new, $emptyPattern, 'IgnoreCase')) {
            $new = [regex]::Replace($new, $emptyPattern, "`"$key`": `"$value`"", 'IgnoreCase')
        } else {
            Say 'The existing settings file has an unexpected layout; it was left unchanged. Open Task Planner and use its setup screen.' 'Red'
            return 6
        }
    }
    $check = $null
    try { $check = $new | ConvertFrom-Json } catch { }
    if ($null -eq $check -or [string]$check.tenantId -ne $TenantId -or [string]$check.clientId -ne $ClientId) {
        Say 'Adding the IDs did not give a valid settings file; it was left unchanged.' 'Red'
        return 6
    }
    if ($CanStop -and -not (Stop-TaskPlanner)) {
        Say 'Task Planner did not exit, so its settings were not changed. Close it from the tray icon and run this again.' 'Red'
        return 8
    }
    if ($CanStop -and [IO.File]::ReadAllText($SettingsFile) -ne $text) {
        return (Set-RegistrationIds $SettingsFile $false) # it saved its settings as it closed: start again from that file
    }
    Copy-Item -LiteralPath $SettingsFile -Destination ($SettingsFile + '.before-deploy') -Force
    $tmp = $SettingsFile + '.deploy.tmp'
    [IO.File]::WriteAllText($tmp, $new, $utf8)
    Move-Item -LiteralPath $tmp -Destination $SettingsFile -Force
    Say 'Added the app registration IDs to the existing settings (copy of the old file: settings.json.before-deploy).' 'Green'
    return 0
}

if ($SettingsTest) {
    exit (Set-RegistrationIds $SettingsTest $false)
}

# ---- Install or update
$installed = Installed-Version
$installedVer = $null
if ($installed) { try { $installedVer = [Version]$installed } catch { } }
if ($installedVer -and $installedVer -gt [Version]$Version -and (Test-Path -LiteralPath $InstalledExe)) {
    Say "v$installed is already installed, newer than this package; it is left as it is."
} elseif ($installed -eq $Version -and (Test-Path -LiteralPath $InstalledExe)) {
    Say "v$Version is already installed."
} else {
    Say "Installing v$Version (installed now: $(if ($installed) { "v$installed" } else { 'none' }))..."
    $p = Start-Process -FilePath $exe -ArgumentList '--install-quiet' -PassThru -Wait
    $now = Installed-Version
    if ($p.ExitCode -ne 0 -or $now -ne $Version) {
        $why = switch ($p.ExitCode) { 10 { 'Task Planner did not exit when asked' } 11 { 'the installed app could not finish the install' } 12 { 'the install did not finish in 2 minutes' } 13 { 'the program files could not be written' } default { "installer exit code $($p.ExitCode)" } }
        Say "Install failed: $why." 'Red'
        Done 8
    }
    Say "Installed v$now." 'Green'
}

# ---- Fill in the app registration IDs
$code = Set-RegistrationIds $SettingsFile $true
if ($code -ne 0) { Done $code }

# ---- Start Task Planner: it signs in with the person's Windows work account
if (-not $Quiet -and -not $NoLaunch) {
    try {
        Start-Process -FilePath $InstalledExe -WorkingDirectory $InstallDir | Out-Null
        Say 'Started Task Planner. Sign in with your work account if Windows asks.' 'Cyan'
    } catch {
        Say 'Could not start Task Planner; open it from the Start menu.' 'Yellow'
    }
}

Done 0
