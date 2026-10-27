#Requires -Version 7.0
<#
.SYNOPSIS
    Keeps the local Comms instance (and optionally AQueen) running. One check per invocation.

.DESCRIPTION
    Run by the per-user Scheduled Task that scripts/install-autostart.ps1 registers (at logon and
    every -IntervalMinutes). Each run:

      1. GET http://localhost:<CommsPort>/health. Healthy -> nothing to do (a recovery message is
         sent if a down alert went out earlier).
      2. Not healthy, but something is already starting or holding the port (a process listening on
         the port, a CommsApp process, or the launcher this script started earlier that is still
         alive) -> do NOT launch a second instance. If it stays unhealthy past the grace period,
         alert.
      3. Nothing running -> launch Comms through its own run-local.ps1, detached and hidden, with
         output appended to <StateDir>\comms.log, then wait up to the grace period for /health.
         Still down -> alert the owner directly through the Telegram Bot API (Comms can't announce
         its own outage).

    Launcher pinning: the launchers are scripts in repos an agent may edit, and they run as the owner.
    install-autostart.ps1 records each launcher's SHA256 in <StateDir>\launchers.json. Before every
    relaunch the keepalive recomputes it; on any mismatch (or no pin) it does NOT launch, logs it and
    sends a rate-limited alert. Re-running install-autostart.ps1 accepts the current version. Git state
    is deliberately not consulted (a repo's git config can be agent-controlled).

    With -IncludeAQueen the same steps run for AQueen (:5000) through AQueenApp/scripts/run-local.ps1,
    but only once Comms is healthy, so the AQueen launcher reuses this Comms instead of starting its own.

    Alerts use the bot token and chat id of Comms' default channel, read from the same
    CommsApp/appsettings.Development.json that run-local.ps1 runs with. Alerts are rate-limited to one
    per -AlertCooldownMinutes per app. The token is never written to the log or the console.

    A run lock (<StateDir>\keepalive.lock, held open exclusively) stops two overlapping runs from both
    launching. Per-app state (down-since, the launcher PID and start time, last alert) lives in
    <StateDir>\state.json.

.PARAMETER IncludeAQueen
    Also watch AQueen on -AQueenPort and relaunch it through AQueenApp/scripts/run-local.ps1.

.PARAMETER AQueenDefaultWorkingDir
    Passed to AQueen's run-local.ps1 as -DefaultWorkingDir. Optional when the
    InboxConsumer__DefaultWorkingDir User env var is set (AQueen's launcher reads it).

.EXAMPLE
    ./scripts/comms-keepalive.ps1
    One check of Comms on :5113; launches it if it is down.

.EXAMPLE
    ./scripts/comms-keepalive.ps1 -IncludeAQueen -AQueenDefaultWorkingDir D:/Git/SomeRepo
#>
[CmdletBinding()]
param(
    [string]$CommsRepo = (Split-Path -Parent $PSScriptRoot),

    [int]$CommsPort = 5113,

    [int]$CommsGraceSeconds = 180,

    [switch]$IncludeAQueen,

    [string]$AQueenRepo = 'D:/Git/AQueenApp',

    [int]$AQueenPort = 5000,

    [string]$AQueenDefaultWorkingDir,

    [int]$AQueenGraceSeconds = 300,

    [int]$AlertCooldownMinutes = 30,

    [string]$StateDir = (Join-Path $env:LOCALAPPDATA 'Comms\keepalive')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------------------------------------
# State
# ---------------------------------------------------------------------------------------------

function New-TargetState {
    @{
        DownSinceUtc     = $null
        LastLaunchUtc    = $null
        LauncherPid      = $null
        LauncherStartUtc = $null
        AlertActive      = $false
        LastAlertUtc     = $null
    }
}

function ConvertTo-Instant {
    param($Value)
    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return $null
    }
    if ($Value -is [DateTimeOffset]) {
        return $Value
    }
    if ($Value -is [DateTime]) {
        return [DateTimeOffset]::new($Value.ToUniversalTime())
    }
    # Persisted as Unix milliseconds: ConvertFrom-Json turns ISO strings into DateTime with a lossy Kind.
    return [DateTimeOffset]::FromUnixTimeMilliseconds([long]$Value)
}

function Read-KeepaliveState {
    param([Parameter(Mandatory)][string]$Path)

    $state = @{}
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        try {
            $raw = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
            foreach ($name in $raw.Keys) {
                $target = New-TargetState
                foreach ($key in @($target.Keys)) {
                    if ($raw[$name].ContainsKey($key)) {
                        $target[$key] = $raw[$name][$key]
                    }
                }
                foreach ($key in 'DownSinceUtc', 'LastLaunchUtc', 'LauncherStartUtc', 'LastAlertUtc') {
                    $target[$key] = ConvertTo-Instant $target[$key]
                }
                $target.AlertActive = [bool]$target.AlertActive
                $state[$name] = $target
            }
        }
        catch {
            # A corrupt state file must not stop the keepalive; start from a clean slate.
            $state = @{}
        }
    }
    return $state
}

function Save-KeepaliveState {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][hashtable]$State
    )

    $serializable = @{}
    foreach ($name in $State.Keys) {
        $copy = @{}
        foreach ($key in $State[$name].Keys) {
            $value = $State[$name][$key]
            $copy[$key] = if ($value -is [DateTimeOffset]) { $value.ToUnixTimeMilliseconds() } else { $value }
        }
        $serializable[$name] = $copy
    }

    $tmp = "$Path.tmp"
    $serializable | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $tmp -Encoding utf8
    Move-Item -LiteralPath $tmp -Destination $Path -Force
}

# ---------------------------------------------------------------------------------------------
# Secrets-safe Telegram alerting
# ---------------------------------------------------------------------------------------------

function Get-JsonProperty {
    param($Object, [string[]]$Path)
    $current = $Object
    foreach ($segment in $Path) {
        if ($null -eq $current) {
            return $null
        }
        $property = $current.PSObject.Properties[$segment]
        if ($null -eq $property) {
            return $null
        }
        $current = $property.Value
    }
    return $current
}

# Resolves the bot token + chat id of Comms' default channel from the env-specific settings file,
# falling back to appsettings.json for DefaultChannel. Returns $null when either value is missing.
function Get-TelegramAlertConfig {
    param(
        [Parameter(Mandatory)][string]$SettingsPath,
        [string]$BaseSettingsPath
    )

    if (-not (Test-Path -LiteralPath $SettingsPath -PathType Leaf)) {
        return $null
    }

    $settings = Get-Content -LiteralPath $SettingsPath -Raw | ConvertFrom-Json
    $channel = Get-JsonProperty $settings 'Comms', 'DefaultChannel'
    if ([string]::IsNullOrWhiteSpace([string]$channel) -and $BaseSettingsPath -and (Test-Path -LiteralPath $BaseSettingsPath -PathType Leaf)) {
        $base = Get-Content -LiteralPath $BaseSettingsPath -Raw | ConvertFrom-Json
        $channel = Get-JsonProperty $base 'Comms', 'DefaultChannel'
    }
    if ([string]::IsNullOrWhiteSpace([string]$channel)) {
        return $null
    }

    $token = [string](Get-JsonProperty $settings 'Comms', 'Channels', $channel, 'Settings', 'BotToken')
    $chatId = [string](Get-JsonProperty $settings 'Comms', 'Channels', $channel, 'Settings', 'ChatId')
    if ([string]::IsNullOrWhiteSpace($token) -or [string]::IsNullOrWhiteSpace($chatId)) {
        return $null
    }

    return @{ Token = $token; ChatId = $chatId; Channel = [string]$channel }
}

function Format-Redacted {
    param([string]$Text, [string]$Secret)
    if ([string]::IsNullOrEmpty($Text) -or [string]::IsNullOrEmpty($Secret)) {
        return $Text
    }
    return $Text.Replace($Secret, '***')
}

function Send-TelegramAlert {
    param(
        [Parameter(Mandatory)][hashtable]$Config,
        [Parameter(Mandatory)][string]$Text,
        [scriptblock]$Log = {}
    )

    $body = @{ chat_id = $Config.ChatId; text = $Text; disable_web_page_preview = $true } | ConvertTo-Json
    try {
        $null = Invoke-RestMethod -Method Post -Uri "https://api.telegram.org/bot$($Config.Token)/sendMessage" `
            -Body $body -ContentType 'application/json; charset=utf-8' -TimeoutSec 15
        return $true
    }
    catch {
        & $Log ("Telegram sendMessage failed: " + (Format-Redacted -Text $_.Exception.Message -Secret $Config.Token))
        return $false
    }
}

# ---------------------------------------------------------------------------------------------
# Decision logic (all side effects go through $Deps so it is testable without HTTP/processes)
# ---------------------------------------------------------------------------------------------

function Send-RateLimitedAlert {
    param(
        [Parameter(Mandatory)][hashtable]$State,
        [Parameter(Mandatory)][string]$Text,
        [Parameter(Mandatory)][DateTimeOffset]$Now,
        [Parameter(Mandatory)][TimeSpan]$Cooldown,
        [Parameter(Mandatory)][hashtable]$Deps
    )

    if ($null -ne $State.LastAlertUtc -and ($Now - $State.LastAlertUtc) -lt $Cooldown) {
        & $Deps.Log "Alert suppressed (rate limit; last alert $($State.LastAlertUtc.ToString('u')))."
        return $false
    }

    if (& $Deps.SendAlert $Text) {
        $State.LastAlertUtc = $Now
        $State.AlertActive = $true
        & $Deps.Log 'Down alert sent.'
        return $true
    }

    # Not sent (no config / network down): leave LastAlertUtc alone so the next run retries.
    return $false
}

# Deps (scriptblocks): TestHealth(url) -> bool; GetListenerPid(port) -> int or $null;
# GetAppProcessIds(name) -> int[]; TestLauncherAlive(pid, startUtc) -> bool;
# Launch(target) -> @{ Pid; StartUtc }; GetNow() -> DateTimeOffset; Sleep(seconds);
# SendAlert(text) -> bool; Log(message).
#
# Target: @{ Name; HealthUrl; Port; ProcessName; GraceSeconds }.
# Returns one of: Healthy, Recovered, Starting, Hung, Launched, LaunchFailed.
function Invoke-KeepaliveTarget {
    param(
        [Parameter(Mandatory)][hashtable]$Target,
        [Parameter(Mandatory)][hashtable]$State,
        [Parameter(Mandatory)][hashtable]$Deps,
        [Parameter(Mandatory)][TimeSpan]$AlertCooldown,
        [int]$PollSeconds = 5
    )

    $name = $Target.Name
    $now = & $Deps.GetNow

    if (& $Deps.TestHealth $Target.HealthUrl) {
        return (Complete-Healthy -Target $Target -State $State -Deps $Deps)
    }

    if ($null -eq $State.DownSinceUtc) {
        $State.DownSinceUtc = $now
    }

    $busy = @()
    $listenerPid = & $Deps.GetListenerPid $Target.Port
    if ($null -ne $listenerPid) {
        $busy += "PID $listenerPid is listening on port $($Target.Port)"
    }
    $appPids = @(& $Deps.GetAppProcessIds $Target.ProcessName)
    if ($appPids.Count -gt 0) {
        $busy += "$($Target.ProcessName) is running (PID $($appPids -join ', '))"
    }
    if ($null -ne $State.LauncherPid -and (& $Deps.TestLauncherAlive $State.LauncherPid $State.LauncherStartUtc)) {
        $busy += "the launcher started by keepalive (PID $($State.LauncherPid)) is still running"
    }

    if ($busy.Count -gt 0) {
        $downFor = $now - $State.DownSinceUtc
        if ($downFor.TotalSeconds -ge $Target.GraceSeconds) {
            & $Deps.Log "$name unhealthy for $([int]$downFor.TotalMinutes) min and $($busy -join '; '); not launching another instance."
            $null = Send-RateLimitedAlert -State $State -Now $now -Cooldown $AlertCooldown -Deps $Deps -Text (
                "[$env:COMPUTERNAME] $name is DOWN: $($Target.HealthUrl) unhealthy for $([int]$downFor.TotalMinutes) min. " +
                "$($busy -join '; '). The keepalive will not start a second instance; check it by hand.")
            return 'Hung'
        }
        & $Deps.Log "$name not healthy yet, but $($busy -join '; '); treating it as starting up."
        return 'Starting'
    }

    # The launcher is a script in a repo an agent may be able to edit, and it runs as the owner.
    # Only run the exact bytes the owner accepted at install time (SHA256 pin, never git state).
    if ($Target.ContainsKey('LauncherPath')) {
        $actualHash = $null
        try {
            $actualHash = & $Deps.GetFileHash $Target.LauncherPath
        }
        catch {
            $actualHash = $null
        }
        $pinned = [string]$Target.PinnedSha256
        if ([string]::IsNullOrWhiteSpace($pinned) -or [string]::IsNullOrWhiteSpace([string]$actualHash) -or
            -not [string]::Equals($pinned, [string]$actualHash, [StringComparison]::OrdinalIgnoreCase)) {
            $reason = if ([string]::IsNullOrWhiteSpace($pinned)) { 'no pinned hash recorded' } else { 'SHA256 differs from the pinned hash' }
            & $Deps.Log "$name is down but its launcher changed since install: $($Target.LauncherPath) ($reason); not launching."
            $null = Send-RateLimitedAlert -State $State -Now $now -Cooldown $AlertCooldown -Deps $Deps -Text (
                "[$env:COMPUTERNAME] $name is DOWN and was NOT relaunched: launcher changed since install: " +
                "$($Target.LauncherPath); re-run install-autostart.ps1 to accept")
            return 'LauncherChanged'
        }
    }

    & $Deps.Log "$name is down and nothing is running; launching it."
    try {
        $launch = & $Deps.Launch $Target
        $State.LauncherPid = $launch.Pid
        $State.LauncherStartUtc = ConvertTo-Instant $launch.StartUtc
        $State.LastLaunchUtc = $now
    }
    catch {
        & $Deps.Log "$name launch failed: $($_.Exception.Message)"
        $null = Send-RateLimitedAlert -State $State -Now $now -Cooldown $AlertCooldown -Deps $Deps -Text (
            "[$env:COMPUTERNAME] $name is DOWN and the keepalive could not launch it: $($_.Exception.Message)")
        return 'LaunchFailed'
    }

    $deadline = $now.AddSeconds($Target.GraceSeconds)
    while ((& $Deps.GetNow) -lt $deadline) {
        & $Deps.Sleep $PollSeconds
        if (& $Deps.TestHealth $Target.HealthUrl) {
            $null = Complete-Healthy -Target $Target -State $State -Deps $Deps
            return 'Launched'
        }
        if (-not (& $Deps.TestLauncherAlive $State.LauncherPid $State.LauncherStartUtc)) {
            & $Deps.Log "$name launcher (PID $($State.LauncherPid)) exited before $name became healthy."
            break
        }
    }

    $failedAt = & $Deps.GetNow
    & $Deps.Log "$name still down after relaunch + $($Target.GraceSeconds) s grace."
    $null = Send-RateLimitedAlert -State $State -Now $failedAt -Cooldown $AlertCooldown -Deps $Deps -Text (
        "[$env:COMPUTERNAME] $name is DOWN: relaunched it but $($Target.HealthUrl) is still unhealthy after " +
        "$($Target.GraceSeconds) s. See the keepalive logs under $StateDir.")
    return 'LaunchFailed'
}

function Complete-Healthy {
    param([hashtable]$Target, [hashtable]$State, [hashtable]$Deps)

    $outcome = 'Healthy'
    if ($State.AlertActive) {
        if (& $Deps.SendAlert "[$env:COMPUTERNAME] $($Target.Name) is back: $($Target.HealthUrl) is healthy again.") {
            $State.AlertActive = $false
            & $Deps.Log "$($Target.Name) recovered; recovery message sent."
        }
        $outcome = 'Recovered'
    }
    $State.DownSinceUtc = $null
    $State.LauncherPid = $null
    $State.LauncherStartUtc = $null
    return $outcome
}

# ---------------------------------------------------------------------------------------------
# Real side effects
# ---------------------------------------------------------------------------------------------

function Test-HttpHealthy {
    param([string]$Url)
    try {
        $response = Invoke-WebRequest -Uri $Url -TimeoutSec 5 -SkipHttpErrorCheck -UseBasicParsing
        return $response.StatusCode -eq 200
    }
    catch {
        return $false
    }
}

function Get-ListenerPid {
    param([int]$Port)
    $connection = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $connection) {
        return $null
    }
    return [int]$connection.OwningProcess
}

function Test-ProcessIdentity {
    param($ProcessId, $StartUtc)
    if ($null -eq $ProcessId) {
        return $false
    }
    $process = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($null -eq $process) {
        return $false
    }
    if ($null -eq $StartUtc) {
        return $true
    }
    # Guard against PID reuse: the PID must belong to the process this script started.
    $delta = [Math]::Abs(($process.StartTime.ToUniversalTime() - (ConvertTo-Instant $StartUtc).UtcDateTime).TotalSeconds)
    return $delta -lt 5
}

function ConvertTo-PsLiteral {
    param([string]$Value)
    return "'" + $Value.Replace("'", "''") + "'"
}

# Starts `pwsh -File <script> <named args>` through WMI so the launcher is NOT a child of the
# Scheduled Task's process tree (ending the task cannot take Comms down with it). Hidden window;
# all output streams appended to $LogPath.
function Start-DetachedLauncher {
    param(
        [Parameter(Mandatory)][string]$ScriptPath,
        [hashtable]$ScriptArguments = @{},
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [Parameter(Mandatory)][string]$LogPath
    )

    $splat = ($ScriptArguments.GetEnumerator() | ForEach-Object { "$($_.Key) = $(ConvertTo-PsLiteral ([string]$_.Value))" }) -join '; '
    $command = "`$a = @{ $splat }; & $(ConvertTo-PsLiteral $ScriptPath) @a *>> $(ConvertTo-PsLiteral $LogPath)"
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $pwsh = (Get-Process -Id $PID).Path
    $commandLine = "`"$pwsh`" -NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand $encoded"

    $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
    $result = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
        CommandLine               = $commandLine
        CurrentDirectory          = $WorkingDirectory
        ProcessStartupInformation = $startup
    }
    if ($result.ReturnValue -ne 0) {
        throw "Win32_Process.Create returned $($result.ReturnValue) for $ScriptPath"
    }

    $process = Get-Process -Id $result.ProcessId -ErrorAction SilentlyContinue
    $startUtc = if ($null -ne $process) { [DateTimeOffset]::new($process.StartTime.ToUniversalTime()) } else { [DateTimeOffset]::UtcNow }
    return @{ Pid = [int]$result.ProcessId; StartUtc = $startUtc }
}

function Move-LogIfLarge {
    param([string]$Path, [long]$MaxBytes)
    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    if ($null -ne $item -and $item.Length -gt $MaxBytes) {
        Move-Item -LiteralPath $Path -Destination "$Path.1" -Force
    }
}

# ---------------------------------------------------------------------------------------------
# Launcher pins (written by install-autostart.ps1, checked before every relaunch)
# ---------------------------------------------------------------------------------------------

function Get-LauncherHash {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Get-NormalizedPath {
    param([string]$Path)
    return [System.IO.Path]::GetFullPath($Path)
}

# Launchers: name -> path. Records each file's current SHA256; re-running accepts the current bytes.
function Write-LauncherPins {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][hashtable]$Launchers
    )

    $pins = @{}
    foreach ($name in $Launchers.Keys) {
        $launcher = Get-NormalizedPath $Launchers[$name]
        $pins[$name] = @{ Path = $launcher; Sha256 = Get-LauncherHash -Path $launcher }
    }

    $directory = Split-Path -Parent $Path
    if (-not [string]::IsNullOrWhiteSpace($directory)) {
        $null = New-Item -ItemType Directory -Path $directory -Force
    }
    $tmp = "$Path.tmp"
    $pins | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $tmp -Encoding utf8
    Move-Item -LiteralPath $tmp -Destination $Path -Force
    return $pins
}

# Returns name -> @{ Path; Sha256 }; empty when the file is missing or unreadable (every launch refused).
function Read-LauncherPins {
    param([Parameter(Mandatory)][string]$Path)
    $pins = @{}
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        try {
            $raw = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
            foreach ($name in $raw.Keys) {
                $pins[$name] = @{ Path = [string]$raw[$name]['Path']; Sha256 = [string]$raw[$name]['Sha256'] }
            }
        }
        catch {
            $pins = @{}
        }
    }
    return $pins
}

# The pinned hash for $LauncherPath, or $null when the pin is missing or recorded for another path.
function Get-PinnedHash {
    param([hashtable]$Pins, [string]$Name, [string]$LauncherPath)
    if (-not $Pins.ContainsKey($Name)) {
        return $null
    }
    $pin = $Pins[$Name]
    if (-not [string]::Equals((Get-NormalizedPath $pin.Path), (Get-NormalizedPath $LauncherPath), [StringComparison]::OrdinalIgnoreCase)) {
        return $null
    }
    return $pin.Sha256
}

# Exclusive run lock: returns the open stream, or $null when another keepalive run holds it.
function Enter-KeepaliveLock {
    param([Parameter(Mandatory)][string]$Path)
    try {
        return [System.IO.File]::Open($Path, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    }
    catch [System.IO.IOException] {
        return $null
    }
}

# Dot-sourced (tests): expose the functions only.
if ($MyInvocation.InvocationName -eq '.') {
    return
}

# ---------------------------------------------------------------------------------------------
# Main
# ---------------------------------------------------------------------------------------------

$null = New-Item -ItemType Directory -Path $StateDir -Force
$logPath = Join-Path $StateDir 'keepalive.log'
$statePath = Join-Path $StateDir 'state.json'
$pinPath = Join-Path $StateDir 'launchers.json'
Move-LogIfLarge -Path $logPath -MaxBytes 1MB

$log = {
    param([string]$Message)
    $line = "$([DateTimeOffset]::Now.ToString('yyyy-MM-dd HH:mm:ss zzz')) $Message"
    Add-Content -LiteralPath $logPath -Value $line -Encoding utf8
    Write-Verbose $line
}.GetNewClosure()

$lock = Enter-KeepaliveLock -Path (Join-Path $StateDir 'keepalive.lock')
if ($null -eq $lock) {
    & $log 'Another keepalive run holds the lock; exiting.'
    exit 0
}

try {
    $commsSettings = Join-Path $CommsRepo 'CommsApp/appsettings.Development.json'
    $commsBaseSettings = Join-Path $CommsRepo 'CommsApp/appsettings.json'
    $alertConfig = $null
    $alertConfigLoaded = $false

    $sendAlert = {
        param([string]$Text)
        if (-not $script:alertConfigLoaded) {
            $script:alertConfigLoaded = $true
            try {
                $script:alertConfig = Get-TelegramAlertConfig -SettingsPath $commsSettings -BaseSettingsPath $commsBaseSettings
            }
            catch {
                & $log "Could not read the Telegram alert config from $commsSettings."
            }
        }
        if ($null -eq $script:alertConfig) {
            & $log "No Telegram alert config (BotToken/ChatId of the default channel in $commsSettings); alert not sent."
            return $false
        }
        return (Send-TelegramAlert -Config $script:alertConfig -Text $Text -Log $log)
    }

    $deps = @{
        TestHealth        = { param($url) Test-HttpHealthy -Url $url }
        GetListenerPid    = { param($port) Get-ListenerPid -Port $port }
        GetAppProcessIds  = { param($name) @(Get-Process -Name $name -ErrorAction SilentlyContinue | ForEach-Object Id) }
        TestLauncherAlive = { param($launcherPid, $startUtc) Test-ProcessIdentity -ProcessId $launcherPid -StartUtc $startUtc }
        Launch            = { param($target) & $target.Launch }
        GetFileHash       = { param($path) Get-LauncherHash -Path $path }
        GetNow            = { [DateTimeOffset]::UtcNow }
        Sleep             = { param($seconds) Start-Sleep -Seconds $seconds }
        SendAlert         = $sendAlert
        Log               = $log
    }

    $pins = Read-LauncherPins -Path $pinPath
    $state = Read-KeepaliveState -Path $statePath
    foreach ($name in 'Comms', 'AQueen') {
        if (-not $state.ContainsKey($name)) {
            $state[$name] = New-TargetState
        }
    }
    $cooldown = [TimeSpan]::FromMinutes($AlertCooldownMinutes)

    $commsLauncher = Join-Path $CommsRepo 'run-local.ps1'
    $commsLog = Join-Path $StateDir 'comms.log'
    $commsTarget = @{
        Name         = 'Comms'
        HealthUrl    = "http://localhost:$CommsPort/health"
        Port         = $CommsPort
        ProcessName  = 'CommsApp'
        LauncherPath = $commsLauncher
        PinnedSha256 = Get-PinnedHash -Pins $pins -Name 'Comms' -LauncherPath $commsLauncher
        GraceSeconds = $CommsGraceSeconds
        Launch       = {
            if (-not (Test-Path -LiteralPath $commsLauncher -PathType Leaf)) {
                throw "Comms launcher not found: $commsLauncher"
            }
            Move-LogIfLarge -Path $commsLog -MaxBytes 20MB
            Start-DetachedLauncher -ScriptPath $commsLauncher -ScriptArguments @{ Port = $CommsPort } `
                -WorkingDirectory $CommsRepo -LogPath $commsLog
        }
    }

    $commsOutcome = Invoke-KeepaliveTarget -Target $commsTarget -State $state.Comms -Deps $deps -AlertCooldown $cooldown
    if ($commsOutcome -notin 'Healthy') {
        & $log "Comms: $commsOutcome"
    }

    if ($IncludeAQueen) {
        if ($commsOutcome -in 'Healthy', 'Recovered', 'Launched') {
            $aqueenLauncher = Join-Path $AQueenRepo 'scripts/run-local.ps1'
            $aqueenLog = Join-Path $StateDir 'aqueen.log'
            $aqueenArgs = @{ CommsRepo = $CommsRepo; CommsPort = $CommsPort; AQueenUrl = "http://localhost:$AQueenPort" }
            if (-not [string]::IsNullOrWhiteSpace($AQueenDefaultWorkingDir)) {
                $aqueenArgs.DefaultWorkingDir = $AQueenDefaultWorkingDir
            }
            $aqueenTarget = @{
                Name         = 'AQueen'
                HealthUrl    = "http://localhost:$AQueenPort/health"
                Port         = $AQueenPort
                ProcessName  = 'AQueenApp'
                LauncherPath = $aqueenLauncher
                PinnedSha256 = Get-PinnedHash -Pins $pins -Name 'AQueen' -LauncherPath $aqueenLauncher
                GraceSeconds = $AQueenGraceSeconds
                Launch       = {
                    if (-not (Test-Path -LiteralPath $aqueenLauncher -PathType Leaf)) {
                        throw "AQueen launcher not found: $aqueenLauncher"
                    }
                    Move-LogIfLarge -Path $aqueenLog -MaxBytes 20MB
                    Start-DetachedLauncher -ScriptPath $aqueenLauncher -ScriptArguments $aqueenArgs `
                        -WorkingDirectory $AQueenRepo -LogPath $aqueenLog
                }
            }
            $aqueenOutcome = Invoke-KeepaliveTarget -Target $aqueenTarget -State $state.AQueen -Deps $deps -AlertCooldown $cooldown
            if ($aqueenOutcome -notin 'Healthy') {
                & $log "AQueen: $aqueenOutcome"
            }
        }
        else {
            & $log "AQueen check skipped: Comms is $commsOutcome (AQueen's launcher would start its own Comms)."
        }
    }

    Save-KeepaliveState -Path $statePath -State $state
}
catch {
    & $log "Keepalive run failed: $($_.Exception.Message)"
    exit 1
}
finally {
    $lock.Dispose()
}
