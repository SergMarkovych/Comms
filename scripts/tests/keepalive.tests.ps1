#Requires -Version 7.0
<#
.SYNOPSIS
    Self-checking tests for comms-keepalive.ps1 and install-autostart.ps1 (no Pester dependency).

.DESCRIPTION
    HTTP, process, launch, clock and Telegram are replaced by in-memory fakes through the keepalive's
    $Deps seam, so nothing here touches the network, a port, a process or the Task Scheduler.
    Exit code 0 = all passed; 1 = at least one failure.

.EXAMPLE
    pwsh -NoProfile -File scripts/tests/keepalive.tests.ps1
#>
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptsDir = Split-Path -Parent $PSScriptRoot
. (Join-Path $scriptsDir 'comms-keepalive.ps1')
. (Join-Path $scriptsDir 'install-autostart.ps1')

$script:failures = 0
$script:passes = 0

function Assert-Equal {
    param($Expected, $Actual, [string]$Because)
    if ($Expected -ne $Actual) {
        throw "Expected '$Expected' but got '$Actual': $Because"
    }
}

function StringAssert-Contains {
    param([string]$Actual, [string]$Expected)
    if (-not $Actual.Contains($Expected)) {
        throw "Expected text containing '$Expected' but got '$Actual'"
    }
}

function Test-Case {
    param([string]$Name, [scriptblock]$Body)
    try {
        & $Body
        $script:passes++
        Write-Host "  [pass] $Name" -ForegroundColor Green
    }
    catch {
        $script:failures++
        Write-Host "  [FAIL] $Name :: $($_.Exception.Message)" -ForegroundColor Red
    }
}

# Fake world. Health answers come from a queue (last answer repeats); the clock advances on Sleep.
function New-FakeWorld {
    param(
        [bool[]]$Health = @($false),
        $ListenerPid = $null,
        [int[]]$AppPids = @(),
        [bool]$LauncherAlive = $true,
        [bool]$AlertSucceeds = $true,
        [DateTimeOffset]$Start = [DateTimeOffset]::new(2026, 10, 27, 12, 0, 0, [TimeSpan]::Zero)
    )

    $world = [pscustomobject]@{
        Health        = [System.Collections.Generic.Queue[bool]]::new()
        LastHealth    = $Health[-1]
        ListenerPid   = $ListenerPid
        AppPids       = $AppPids
        LauncherAlive = $LauncherAlive
        AlertSucceeds = $AlertSucceeds
        Now           = $Start
        Launches      = 0
        Alerts        = [System.Collections.Generic.List[string]]::new()
        Logs          = [System.Collections.Generic.List[string]]::new()
    }
    foreach ($answer in $Health) {
        $world.Health.Enqueue($answer)
    }

    $deps = @{
        TestHealth        = { param($url) if ($world.Health.Count -gt 0) { $world.LastHealth = $world.Health.Dequeue() }; $world.LastHealth }.GetNewClosure()
        GetListenerPid    = { param($port) $world.ListenerPid }.GetNewClosure()
        GetAppProcessIds  = { param($name) $world.AppPids }.GetNewClosure()
        TestLauncherAlive = { param($launcherPid, $startUtc) ($null -ne $launcherPid) -and $world.LauncherAlive }.GetNewClosure()
        Launch            = { param($target) $world.Launches++; @{ Pid = 4242; StartUtc = $world.Now } }.GetNewClosure()
        GetNow            = { $world.Now }.GetNewClosure()
        Sleep             = { param($seconds) $world.Now = $world.Now.AddSeconds($seconds) }.GetNewClosure()
        SendAlert         = { param($text) $world.Alerts.Add($text); $world.AlertSucceeds }.GetNewClosure()
        Log               = { param($message) $world.Logs.Add($message) }.GetNewClosure()
    }
    $world | Add-Member -NotePropertyName Deps -NotePropertyValue $deps
    return $world
}

$target = @{ Name = 'Comms'; HealthUrl = 'http://localhost:5113/health'; Port = 5113; ProcessName = 'CommsApp'; GraceSeconds = 180 }
$cooldown = [TimeSpan]::FromMinutes(30)

function Invoke-Cycle {
    param($World, [hashtable]$State)
    Invoke-KeepaliveTarget -Target $target -State $State -Deps $World.Deps -AlertCooldown $cooldown
}

Write-Host 'comms-keepalive.ps1' -ForegroundColor Cyan

Test-Case 'healthy -> no launch, no alert' {
    $world = New-FakeWorld -Health @($true)
    $state = New-TargetState
    Assert-Equal 'Healthy' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 0 $world.Launches 'a healthy Comms must not be relaunched'
    Assert-Equal 0 $world.Alerts.Count 'no alert when healthy'
}

Test-Case 'down with nothing running -> exactly one launch, healthy within grace, no alert' {
    $world = New-FakeWorld -Health @($false, $false, $true)
    $state = New-TargetState
    Assert-Equal 'Launched' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 1 $world.Launches 'one launch'
    Assert-Equal 0 $world.Alerts.Count 'came up within grace, so no alert'
    Assert-Equal $null $state.DownSinceUtc 'down-since cleared once healthy'
}

Test-Case 'down but a process listens on the port (starting) -> no second launch' {
    $world = New-FakeWorld -Health @($false) -ListenerPid 17168
    $state = New-TargetState
    Assert-Equal 'Starting' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 0 $world.Launches 'must not launch while the port is held'
}

Test-Case 'down but CommsApp is running and not listening yet -> no second launch' {
    $world = New-FakeWorld -Health @($false) -AppPids @(31337)
    $state = New-TargetState
    Assert-Equal 'Starting' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 0 $world.Launches 'must not launch while CommsApp is starting'
}

Test-Case 'launcher from the previous run still alive (still building) -> no second launch' {
    $world = New-FakeWorld -Health @($false)
    $state = New-TargetState
    $state.LauncherPid = 4242
    $state.LauncherStartUtc = $world.Now.AddSeconds(-30)
    $state.DownSinceUtc = $world.Now.AddSeconds(-30)
    Assert-Equal 'Starting' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 0 $world.Launches 'the earlier launch is still in progress'
}

Test-Case 'two back-to-back runs while starting -> only the first launches' {
    $world = New-FakeWorld -Health @($false)
    $state = New-TargetState
    $first = Invoke-Cycle $world $state
    Assert-Equal 'LaunchFailed' $first 'stays down through the grace period'
    $second = Invoke-Cycle $world $state
    Assert-Equal 1 $world.Launches 'second run sees the live launcher and does not launch again'
    Assert-Equal 'Hung' $second 'down past grace with the launcher alive is reported, not relaunched'
}

Test-Case 'still down after relaunch + grace -> one alert, rate-limited to 1 per 30 min' {
    $world = New-FakeWorld -Health @($false) -LauncherAlive $false
    $state = New-TargetState
    Assert-Equal 'LaunchFailed' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 1 $world.Alerts.Count 'first failure alerts'
    StringAssert-Contains $world.Alerts[0] 'DOWN'

    $world.Now = $world.Now.AddMinutes(15)
    $null = Invoke-Cycle $world $state
    Assert-Equal 2 $world.Launches 'a dead launcher is retried on the next run'
    Assert-Equal 1 $world.Alerts.Count 'second failure inside 30 min is suppressed'

    $world.Now = $world.Now.AddMinutes(16)
    $null = Invoke-Cycle $world $state
    Assert-Equal 2 $world.Alerts.Count 'after the 30 min cooldown it alerts again'
}

Test-Case 'recovery after an alert -> one recovery message, alert state cleared' {
    $world = New-FakeWorld -Health @($true)
    $state = New-TargetState
    $state.AlertActive = $true
    $state.LastAlertUtc = $world.Now.AddMinutes(-5)
    Assert-Equal 'Recovered' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 1 $world.Alerts.Count 'recovery message sent'
    StringAssert-Contains $world.Alerts[0] 'back'
    Assert-Equal $false $state.AlertActive 'alert state cleared'
    Assert-Equal 'Healthy' (Invoke-Cycle $world $state) 'next healthy run'
    Assert-Equal 1 $world.Alerts.Count 'no second recovery message'
}

Test-Case 'healthy without a prior alert -> no recovery message' {
    $world = New-FakeWorld -Health @($true)
    $state = New-TargetState
    $state.DownSinceUtc = $world.Now.AddMinutes(-1)
    $null = Invoke-Cycle $world $state
    Assert-Equal 0 $world.Alerts.Count 'nothing to recover from'
}

Test-Case 'failed alert send is not counted -> retried next run' {
    $world = New-FakeWorld -Health @($false) -LauncherAlive $false -AlertSucceeds $false
    $state = New-TargetState
    $null = Invoke-Cycle $world $state
    Assert-Equal $null $state.LastAlertUtc 'an unsent alert must not start the cooldown'
    Assert-Equal $false $state.AlertActive 'no recovery owed for an alert that never went out'
}

Test-Case 'hung instance past grace -> alert, never a launch' {
    $world = New-FakeWorld -Health @($false) -ListenerPid 17168
    $state = New-TargetState
    $state.DownSinceUtc = $world.Now.AddMinutes(-15)
    Assert-Equal 'Hung' (Invoke-Cycle $world $state) 'outcome'
    Assert-Equal 0 $world.Launches 'no second instance next to a hung one'
    Assert-Equal 1 $world.Alerts.Count 'owner is told'
}

Test-Case 'state round-trips through state.json (Unix ms timestamps)' {
    $path = Join-Path ([System.IO.Path]::GetTempPath()) "keepalive-test-$([guid]::NewGuid()).json"
    try {
        $when = [DateTimeOffset]::new(2026, 10, 27, 12, 34, 56, [TimeSpan]::Zero)
        $state = @{ Comms = New-TargetState }
        $state.Comms.LastAlertUtc = $when
        $state.Comms.AlertActive = $true
        $state.Comms.LauncherPid = 4242
        Save-KeepaliveState -Path $path -State $state
        $loaded = Read-KeepaliveState -Path $path
        Assert-Equal $when $loaded.Comms.LastAlertUtc 'timestamp survives'
        Assert-Equal $true $loaded.Comms.AlertActive 'flag survives'
        Assert-Equal 4242 $loaded.Comms.LauncherPid 'pid survives'
    }
    finally {
        Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
    }
}

Test-Case 'corrupt state.json -> clean slate, no throw' {
    $path = Join-Path ([System.IO.Path]::GetTempPath()) "keepalive-test-$([guid]::NewGuid()).json"
    try {
        Set-Content -LiteralPath $path -Value '{ not json'
        Assert-Equal 0 (Read-KeepaliveState -Path $path).Count 'empty state'
    }
    finally {
        Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
    }
}

Test-Case 'Telegram config resolves the default channel token + chat id (fixture)' {
    $dir = Join-Path ([System.IO.Path]::GetTempPath()) "keepalive-test-$([guid]::NewGuid())"
    $null = New-Item -ItemType Directory -Path $dir
    try {
        $dev = Join-Path $dir 'appsettings.Development.json'
        $base = Join-Path $dir 'appsettings.json'
        Set-Content -LiteralPath $base -Value '{ "Comms": { "DefaultChannel": "approvals" } }'
        Set-Content -LiteralPath $dev -Value '{ "Comms": { "Channels": { "approvals": { "Settings": { "BotToken": "123:fake", "ChatId": "-100" } } } } }'
        $config = Get-TelegramAlertConfig -SettingsPath $dev -BaseSettingsPath $base
        Assert-Equal '123:fake' $config.Token 'token from the default channel'
        Assert-Equal '-100' $config.ChatId 'chat id from the default channel'

        Set-Content -LiteralPath $dev -Value '{ "Comms": { "DefaultChannel": "approvals", "Channels": { "approvals": { "Settings": { "ChatId": "-100" } } } } }'
        Assert-Equal $null (Get-TelegramAlertConfig -SettingsPath $dev -BaseSettingsPath $base) 'missing token -> no config'
    }
    finally {
        Remove-Item -LiteralPath $dir -Recurse -ErrorAction SilentlyContinue
    }
}

Test-Case 'a failed Telegram send never logs the token' {
    $logs = [System.Collections.Generic.List[string]]::new()
    $config = @{ Token = 'SECRET-TOKEN-123'; ChatId = '1' }
    # Unreachable host: Invoke-RestMethod fails fast and the error text is redacted before logging.
    function Invoke-RestMethod { throw "POST https://api.telegram.org/botSECRET-TOKEN-123/sendMessage failed" }
    $sent = Send-TelegramAlert -Config $config -Text 'x' -Log { param($m) $logs.Add($m) }.GetNewClosure()
    Remove-Item Function:\Invoke-RestMethod
    Assert-Equal $false $sent 'send reported as failed'
    Assert-Equal 1 $logs.Count 'failure logged'
    if ($logs[0].Contains('SECRET-TOKEN-123')) {
        throw "token leaked into log: $($logs[0])"
    }
}

Test-Case 'run lock is exclusive' {
    $path = Join-Path ([System.IO.Path]::GetTempPath()) "keepalive-test-$([guid]::NewGuid()).lock"
    $first = Enter-KeepaliveLock -Path $path
    try {
        Assert-Equal $true ($null -ne $first) 'first run gets the lock'
        Assert-Equal $null (Enter-KeepaliveLock -Path $path) 'overlapping run is refused'
    }
    finally {
        $first.Dispose()
        Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
    }
}

Write-Host 'launcher pinning' -ForegroundColor Cyan

function New-PinnedTarget {
    param([string]$LauncherPath, [string]$PinnedSha256)
    $pinned = $target.Clone()
    $pinned.LauncherPath = $LauncherPath
    $pinned.PinnedSha256 = $PinnedSha256
    return $pinned
}

Test-Case 'launcher hash unchanged -> launches' {
    $world = New-FakeWorld -Health @($false, $true)
    $world.Deps.GetFileHash = { param($path) 'AAAA' }
    $state = New-TargetState
    $result = Invoke-KeepaliveTarget -Target (New-PinnedTarget 'D:\Git\Comms\run-local.ps1' 'AAAA') -State $state -Deps $world.Deps -AlertCooldown $cooldown
    Assert-Equal 'Launched' $result 'outcome'
    Assert-Equal 1 $world.Launches 'pinned launcher is launched'
    Assert-Equal 0 $world.Alerts.Count 'no alert'
}

Test-Case 'launcher hash changed -> no launch, one alert naming the path, rate-limited' {
    $world = New-FakeWorld -Health @($false)
    $world.Deps.GetFileHash = { param($path) 'BBBB' }
    $state = New-TargetState
    $pinnedTarget = New-PinnedTarget 'D:\Git\AQueenApp\scripts\run-local.ps1' 'AAAA'
    $result = Invoke-KeepaliveTarget -Target $pinnedTarget -State $state -Deps $world.Deps -AlertCooldown $cooldown
    Assert-Equal 'LauncherChanged' $result 'outcome'
    Assert-Equal 0 $world.Launches 'a modified launcher must never run'
    Assert-Equal 1 $world.Alerts.Count 'owner is alerted'
    StringAssert-Contains $world.Alerts[0] 'launcher changed since install: D:\Git\AQueenApp\scripts\run-local.ps1'
    StringAssert-Contains $world.Alerts[0] 're-run install-autostart.ps1 to accept'
    if (-not ($world.Logs | Where-Object { $_.Contains('launcher changed since install') })) {
        throw 'refusal must be logged'
    }

    $world.Now = $world.Now.AddMinutes(15)
    $null = Invoke-KeepaliveTarget -Target $pinnedTarget -State $state -Deps $world.Deps -AlertCooldown $cooldown
    Assert-Equal 0 $world.Launches 'still refused on the next run'
    Assert-Equal 1 $world.Alerts.Count 'second refusal inside 30 min is suppressed'
}

Test-Case 'no pin recorded -> no launch' {
    $world = New-FakeWorld -Health @($false)
    $world.Deps.GetFileHash = { param($path) 'AAAA' }
    $state = New-TargetState
    $result = Invoke-KeepaliveTarget -Target (New-PinnedTarget 'D:\Git\Comms\run-local.ps1' $null) -State $state -Deps $world.Deps -AlertCooldown $cooldown
    Assert-Equal 'LauncherChanged' $result 'an unpinned launcher is treated as unverified'
    Assert-Equal 0 $world.Launches 'unverified launcher must not run'
}

Test-Case 'reinstall updates the pin (real SHA256 on a temp launcher)' {
    $dir = Join-Path ([System.IO.Path]::GetTempPath()) "keepalive-test-$([guid]::NewGuid())"
    $null = New-Item -ItemType Directory -Path $dir
    try {
        $launcher = Join-Path $dir 'run-local.ps1'
        $pinFile = Join-Path $dir 'launchers.json'
        Set-Content -LiteralPath $launcher -Value 'Write-Host original'
        Write-LauncherPins -Path $pinFile -Launchers @{ Comms = $launcher }
        $firstPin = (Read-LauncherPins -Path $pinFile).Comms

        Set-Content -LiteralPath $launcher -Value 'Write-Host tampered'
        $world = New-FakeWorld -Health @($false)
        $world.Deps.GetFileHash = { param($path) Get-LauncherHash -Path $path }
        $state = New-TargetState
        $result = Invoke-KeepaliveTarget -Target (New-PinnedTarget $launcher $firstPin.Sha256) -State $state -Deps $world.Deps -AlertCooldown $cooldown
        Assert-Equal 'LauncherChanged' $result 'tampered launcher refused'

        Write-LauncherPins -Path $pinFile -Launchers @{ Comms = $launcher }
        $secondPin = (Read-LauncherPins -Path $pinFile).Comms
        Assert-Equal $true ($firstPin.Sha256 -ne $secondPin.Sha256) 'reinstall records the new hash'
        Assert-Equal (Get-FileHash -LiteralPath $launcher -Algorithm SHA256).Hash $secondPin.Sha256 'pin is the SHA256 of the current file'

        $world2 = New-FakeWorld -Health @($false, $true)
        $world2.Deps.GetFileHash = { param($path) Get-LauncherHash -Path $path }
        $result2 = Invoke-KeepaliveTarget -Target (New-PinnedTarget $launcher $secondPin.Sha256) -State (New-TargetState) -Deps $world2.Deps -AlertCooldown $cooldown
        Assert-Equal 'Launched' $result2 'accepted launcher runs after reinstall'
    }
    finally {
        Remove-Item -LiteralPath $dir -Recurse -ErrorAction SilentlyContinue
    }
}

Write-Host 'install-autostart.ps1' -ForegroundColor Cyan

Test-Case 'default interval is 15 min, with a logon trigger that repeats' {
    $command = Get-Command (Join-Path $scriptsDir 'install-autostart.ps1')
    $parameter = $command.ScriptBlock.Ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq 'IntervalMinutes' }
    Assert-Equal 15 $parameter.DefaultValue.Value 'install-autostart.ps1 -IntervalMinutes defaults to 15'
    $definition = New-KeepaliveTaskDefinition -KeepaliveScript 'C:\x\comms-keepalive.ps1' -IntervalMinutes 15 -UserId 'HOST\owner'
    Assert-Equal 2 $definition.Triggers.Count 'logon + immediate repeating trigger'
    $logon = $definition.Triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' }
    Assert-Equal 'HOST\owner' $logon.UserId 'logon trigger scoped to the owner'
    Assert-Equal 'PT15M' $logon.Repetition.Interval 'logon trigger repeats every 15 min'
    foreach ($trigger in $definition.Triggers) {
        Assert-Equal 'PT15M' $trigger.Repetition.Interval 'every trigger repeats every 15 min'
        Assert-Equal $true ([string]::IsNullOrEmpty($trigger.Repetition.Duration)) 'repetition is indefinite'
    }
    Assert-Equal 'Interactive' ([string]$definition.Principal.LogonType) 'no stored password'
    Assert-Equal 'Limited' ([string]$definition.Principal.RunLevel) 'not elevated'
    Assert-Equal 'IgnoreNew' ([string]$definition.Settings.MultipleInstances) 'no overlapping runs'
}

Test-Case '-IntervalMinutes is honoured' {
    $definition = New-KeepaliveTaskDefinition -KeepaliveScript 'C:\x\comms-keepalive.ps1' -IntervalMinutes 5 -UserId 'HOST\owner'
    foreach ($trigger in $definition.Triggers) {
        Assert-Equal 'PT5M' $trigger.Repetition.Interval 'custom interval on every trigger'
    }
}

Test-Case 'action passes -IncludeAQueen and its working dir through' {
    $definition = New-KeepaliveTaskDefinition -KeepaliveScript 'C:\x\comms-keepalive.ps1' -IntervalMinutes 15 -UserId 'HOST\owner' `
        -CommsRepo 'D:\Git\Comms' -IncludeAQueen -AQueenRepo 'D:/Git/AQueenApp' -AQueenDefaultWorkingDir 'D:/Git/Some Repo'
    StringAssert-Contains $definition.ArgumentLine '-CommsRepo "D:\Git\Comms"'
    StringAssert-Contains $definition.ArgumentLine '-IncludeAQueen'
    StringAssert-Contains $definition.ArgumentLine '-AQueenDefaultWorkingDir "D:/Git/Some Repo"'
    StringAssert-Contains $definition.ArgumentLine '-WindowStyle Hidden'
}

Test-Case 'power check parses the AC timeout from powercfg output' {
    $sleeping = @('    Current AC Power Setting Index: 0x00000708', '    Current DC Power Setting Index: 0x00000384')
    Assert-Equal 1800 (Get-AcPowerTimeoutSeconds -PowercfgOutput $sleeping) '0x708 = 1800 s'
    Assert-Equal 0 (Get-AcPowerTimeoutSeconds -PowercfgOutput @('Current AC Power Setting Index: 0x00000000')) 'never sleeps'
    Assert-Equal $null (Get-AcPowerTimeoutSeconds -PowercfgOutput @('garbage')) 'unreadable'
}

Write-Host ''
Write-Host "$script:passes passed, $script:failures failed" -ForegroundColor $(if ($script:failures -eq 0) { 'Green' } else { 'Red' })
exit [int]($script:failures -gt 0)
