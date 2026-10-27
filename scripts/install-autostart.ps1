#Requires -Version 7.0
<#
.SYNOPSIS
    Registers (or removes) the per-user Scheduled Task that keeps Comms running.

.DESCRIPTION
    Owner-run, idempotent, no admin needed. Registers ONE Scheduled Task for the current user that
    runs scripts/comms-keepalive.ps1:
      - at logon, then every -IntervalMinutes (default 15) for as long as the user stays logged on;
      - once right after install (same repetition), so it is active without logging off and on.

    The task runs as you, non-elevated, only while you are logged on (Interactive logon type): no
    password is stored, and Comms runs exactly the way run-local.ps1 runs it today (same config, same
    secrets file, same working dir). The keepalive never starts a second instance while one is
    healthy or still starting; see comms-keepalive.ps1.

    It also CHECKS (never changes) the power plan: if the box sleeps or hibernates on AC power,
    Comms goes down with it, so it prints a warning and the exact powercfg command to fix it.

    It pins the SHA256 of each launcher it will use (Comms run-local.ps1, plus AQueen's with
    -IncludeAQueen) in %LOCALAPPDATA%\Comms\keepalive\launchers.json. The keepalive refuses to relaunch
    a launcher whose content no longer matches, and alerts instead. Re-run this script to accept an
    intended launcher change.

    Re-running updates the task in place. -Uninstall removes the task; it does not stop a running
    Comms or AQueen. Supports -WhatIf.

.PARAMETER IntervalMinutes
    How often the keepalive runs after logon. Default 15.

.PARAMETER CommsRepo
    The Comms clone the keepalive launches (its run-local.ps1 and CommsApp/appsettings.Development.json).
    Default: the repo this script lives in. Run the installer from the owner's main clone, not a worktree.

.PARAMETER IncludeAQueen
    Have the keepalive also watch AQueen (:5000) and relaunch it through AQueenApp/scripts/run-local.ps1.

.PARAMETER AQueenDefaultWorkingDir
    Passed through to AQueen's run-local.ps1 -DefaultWorkingDir. Needed with -IncludeAQueen unless the
    InboxConsumer__DefaultWorkingDir User env var is set.

.EXAMPLE
    pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -WhatIf

.EXAMPLE
    pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1

.EXAMPLE
    pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -IncludeAQueen -AQueenDefaultWorkingDir D:/Git/SomeRepo

.EXAMPLE
    pwsh -NoProfile -File D:/Git/Comms/scripts/install-autostart.ps1 -Uninstall
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [ValidateRange(1, 1440)]
    [int]$IntervalMinutes = 15,

    [string]$CommsRepo = (Split-Path -Parent $PSScriptRoot),

    [switch]$IncludeAQueen,

    [string]$AQueenRepo = 'D:/Git/AQueenApp',

    [string]$AQueenDefaultWorkingDir,

    [string]$TaskName = 'CommsKeepalive',

    [switch]$Uninstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$keepaliveScript = Join-Path $PSScriptRoot 'comms-keepalive.ps1'

# Parses `powercfg /query SCHEME_CURRENT SUB_SLEEP <setting>` output; returns the AC index in
# seconds, or $null when it can't be read.
function Get-AcPowerTimeoutSeconds {
    param([string[]]$PowercfgOutput)
    foreach ($line in $PowercfgOutput) {
        if ($line -match 'Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)') {
            return [Convert]::ToInt64($Matches[1], 16)
        }
    }
    return $null
}

function Test-AcPowerSettings {
    $checks = @(
        @{ Alias = 'STANDBYIDLE'; Label = 'Sleep'; Fix = 'powercfg /change standby-timeout-ac 0' },
        @{ Alias = 'HIBERNATEIDLE'; Label = 'Hibernate'; Fix = 'powercfg /change hibernate-timeout-ac 0' }
    )
    $ok = $true
    foreach ($check in $checks) {
        $output = & powercfg /query SCHEME_CURRENT SUB_SLEEP $check.Alias 2>$null
        $seconds = Get-AcPowerTimeoutSeconds -PowercfgOutput $output
        if ($null -eq $seconds) {
            Write-Warning "Could not read the AC $($check.Label.ToLowerInvariant()) timeout (powercfg /query SCHEME_CURRENT SUB_SLEEP $($check.Alias))."
            $ok = $false
        }
        elseif ($seconds -gt 0) {
            Write-Warning ("$($check.Label) on AC power is set to $([int]($seconds / 60)) min: Comms stops answering while the box sleeps. " +
                "This script does not change power settings. To keep it awake on AC, run: $($check.Fix)")
            $ok = $false
        }
        else {
            Write-Host "  [ok] $($check.Label) on AC power: never" -ForegroundColor Green
        }
    }
    return $ok
}

function Get-CurrentUserId {
    return [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
}

function New-KeepaliveTaskDefinition {
    param(
        [Parameter(Mandatory)][string]$KeepaliveScript,
        [Parameter(Mandatory)][int]$IntervalMinutes,
        [Parameter(Mandatory)][string]$UserId,
        [string]$CommsRepo,
        [switch]$IncludeAQueen,
        [string]$AQueenRepo,
        [string]$AQueenDefaultWorkingDir,
        [string]$PwshPath = (Join-Path $PSHOME 'pwsh.exe'),
        [DateTime]$Now = (Get-Date)
    )

    $arguments = @('-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-File', "`"$KeepaliveScript`"")
    if (-not [string]::IsNullOrWhiteSpace($CommsRepo)) {
        $arguments += @('-CommsRepo', "`"$CommsRepo`"")
    }
    if ($IncludeAQueen) {
        $arguments += @('-IncludeAQueen', '-AQueenRepo', "`"$AQueenRepo`"")
        if (-not [string]::IsNullOrWhiteSpace($AQueenDefaultWorkingDir)) {
            $arguments += @('-AQueenDefaultWorkingDir', "`"$AQueenDefaultWorkingDir`"")
        }
    }
    $argumentLine = $arguments -join ' '

    $action = New-ScheduledTaskAction -Execute $PwshPath -Argument $argumentLine -WorkingDirectory (Split-Path -Parent $KeepaliveScript)

    # No -RepetitionDuration: the repetition runs indefinitely.
    $interval = New-TimeSpan -Minutes $IntervalMinutes
    $repeating = New-ScheduledTaskTrigger -Once -At $Now.AddMinutes(1) -RepetitionInterval $interval
    $logon = New-ScheduledTaskTrigger -AtLogOn -User $UserId
    $logon.Repetition = $repeating.Repetition

    $principal = New-ScheduledTaskPrincipal -UserId $UserId -LogonType Interactive -RunLevel Limited

    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 10)

    return @{
        Action       = $action
        Triggers     = @($logon, $repeating)
        Principal    = $principal
        Settings     = $settings
        ArgumentLine = $argumentLine
        PwshPath     = $PwshPath
    }
}

# Dot-sourced (tests): expose the functions only.
if ($MyInvocation.InvocationName -eq '.') {
    return
}

$existing = Get-ScheduledTask -TaskName $TaskName -TaskPath '\' -ErrorAction SilentlyContinue

if ($Uninstall) {
    Write-Host "Plan: remove Scheduled Task '\$TaskName' (running Comms/AQueen instances are left alone)." -ForegroundColor Cyan
    if ($null -eq $existing) {
        Write-Host "  Task '\$TaskName' is not registered; nothing to do."
        return
    }
    if ($PSCmdlet.ShouldProcess("Scheduled Task '\$TaskName'", 'Unregister')) {
        Unregister-ScheduledTask -TaskName $TaskName -TaskPath '\' -Confirm:$false
        Write-Host "  Removed '\$TaskName'. Keepalive state/logs remain under $(Join-Path $env:LOCALAPPDATA 'Comms\keepalive')." -ForegroundColor Green
    }
    return
}

$userId = Get-CurrentUserId
Write-Host "Plan: Comms autostart + keepalive for $userId" -ForegroundColor Cyan

# --- Preflight (read-only; never prints secret values) -------------------------------------------
$problems = @()
$commsLauncher = Join-Path $commsRepo 'run-local.ps1'
$commsSettings = Join-Path $commsRepo 'CommsApp/appsettings.Development.json'
foreach ($required in $keepaliveScript, $commsLauncher) {
    if (Test-Path -LiteralPath $required -PathType Leaf) {
        Write-Host "  [ok] $required"
    }
    else {
        $problems += "missing $required"
    }
}

if (Test-Path -LiteralPath $commsSettings -PathType Leaf) {
    Write-Host "  [ok] $commsSettings (Comms config the keepalive launches with)"
    # Child scope: dot-sourcing the keepalive binds its param defaults, which must not clobber ours.
    $alertConfig = & {
        . $keepaliveScript
        Get-TelegramAlertConfig -SettingsPath $commsSettings -BaseSettingsPath (Join-Path $commsRepo 'CommsApp/appsettings.json')
    }
    if ($null -eq $alertConfig) {
        Write-Warning "No BotToken/ChatId for the default channel in ${commsSettings}: the keepalive can relaunch Comms but cannot send outage alerts."
    }
    else {
        Write-Host "  [ok] Outage alerts: bot token + chat id of channel '$($alertConfig.Channel)' found (values not shown)"
    }
    $alertConfig = $null
}
else {
    $problems += "missing $commsSettings (copy appsettings.Development.example.json and fill it in; see RUN-LOCAL.md)"
}

if ($IncludeAQueen) {
    $aqueenLauncher = Join-Path $AQueenRepo 'scripts/run-local.ps1'
    if (Test-Path -LiteralPath $aqueenLauncher -PathType Leaf) {
        Write-Host "  [ok] $aqueenLauncher"
    }
    else {
        $problems += "missing $aqueenLauncher"
    }
    $workingDirFromEnv = [Environment]::GetEnvironmentVariable('InboxConsumer__DefaultWorkingDir', 'User')
    if ([string]::IsNullOrWhiteSpace($AQueenDefaultWorkingDir) -and [string]::IsNullOrWhiteSpace($workingDirFromEnv)) {
        $problems += 'AQueen needs -AQueenDefaultWorkingDir (or the InboxConsumer__DefaultWorkingDir User env var)'
    }
}

$powerOk = Test-AcPowerSettings

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) {
        Write-Warning $problem
    }
    if (-not $WhatIfPreference) {
        throw "Preflight failed ($($problems.Count) problem(s)); task not registered."
    }
}

$definition = New-KeepaliveTaskDefinition -KeepaliveScript $keepaliveScript -IntervalMinutes $IntervalMinutes -UserId $userId `
    -CommsRepo $CommsRepo -IncludeAQueen:$IncludeAQueen -AQueenRepo $AQueenRepo -AQueenDefaultWorkingDir $AQueenDefaultWorkingDir

$verb = if ($null -eq $existing) { 'Register' } else { 'Update' }
Write-Host "  Task      : \$TaskName ($verb)"
Write-Host "  Runs as   : $userId, non-elevated, only while logged on (no stored password)"
Write-Host "  Triggers  : at logon, then every $IntervalMinutes min; also once at $((Get-Date).AddMinutes(1).ToString('HH:mm')) today, then every $IntervalMinutes min"
Write-Host "  Action    : $($definition.PwshPath) $($definition.ArgumentLine)"
Write-Host "  Watches   : Comms http://localhost:5113/health$(if ($IncludeAQueen) { ' + AQueen http://localhost:5000/health' })"
Write-Host "  State/logs: $(Join-Path $env:LOCALAPPDATA 'Comms\keepalive')"
if (-not $powerOk) {
    Write-Host '  Power     : WARNING (see above). Not changed by this script.' -ForegroundColor Yellow
}

# --- Launcher pins: the keepalive refuses to relaunch any launcher whose SHA256 differs from these ---
$pinPath = Join-Path $env:LOCALAPPDATA 'Comms\keepalive\launchers.json'
$launchers = @{ Comms = $commsLauncher }
if ($IncludeAQueen) {
    $launchers.AQueen = $aqueenLauncher
}
foreach ($name in $launchers.Keys | Sort-Object) {
    $hash = if (Test-Path -LiteralPath $launchers[$name] -PathType Leaf) { (Get-FileHash -LiteralPath $launchers[$name] -Algorithm SHA256).Hash } else { '<missing>' }
    Write-Host "  Pin       : $name $($launchers[$name]) SHA256 $hash"
}
Write-Host "  Pin file  : $pinPath (re-running this script accepts the launchers' current content)"

if ($PSCmdlet.ShouldProcess($pinPath, "Pin SHA256 of $($launchers.Count) launcher(s)")) {
    $null = & {
        . $keepaliveScript
        Write-LauncherPins -Path $pinPath -Launchers $launchers
    }
    Write-Host '  Pinned.' -ForegroundColor Green
}

if ($PSCmdlet.ShouldProcess("Scheduled Task '\$TaskName' for $userId (every $IntervalMinutes min + at logon)", $verb)) {
    $null = Register-ScheduledTask -TaskName $TaskName -TaskPath '\' -Action $definition.Action -Trigger $definition.Triggers `
        -Principal $definition.Principal -Settings $definition.Settings `
        -Description 'Keeps the local Comms instance running (Comms/scripts/comms-keepalive.ps1, AB#858).' -Force
    Write-Host "  $verb done. First run in about a minute; logs: $(Join-Path $env:LOCALAPPDATA 'Comms\keepalive\keepalive.log')" -ForegroundColor Green
}
