#Requires -Version 7.0
<#
.SYNOPSIS
    Runs the Comms service (CommsApp) as a local instance for development.

.DESCRIPTION
    Sets ASPNETCORE_ENVIRONMENT for the current process, then starts CommsApp via
    `dotnet run` bound to http://localhost:<Port>. Local-only launcher — Azure deploy
    is covered separately by DevOps/RUNBOOK.md. This script changes no runtime code and
    holds no business logic.

    Prereqs and full endpoint/auth/config reference: see RUN-LOCAL.md (alongside this script).

.PARAMETER Port
    TCP port to bind the HTTP listener to. Default 5113.

.PARAMETER Environment
    ASP.NET Core environment name. Default 'Development' (loads appsettings.Development.json).

.EXAMPLE
    ./run-local.ps1
    Starts CommsApp on http://localhost:5113 in the Development environment.

.EXAMPLE
    ./run-local.ps1 -Port 8080
    Starts CommsApp on http://localhost:8080.

.NOTES
    Press Ctrl+C to stop the service. The process runs in the foreground and streams logs.
#>
[CmdletBinding()]
param(
    [int]$Port = 5113,

    [string]$Environment = 'Development'
)

$ErrorActionPreference = 'Stop'

# Run from this script's directory so the relative --project path and the SQLite files
# (comms-pending.db / comms-inbox.db, created relative to the run CWD) resolve to the repo.
$repoRoot = $PSScriptRoot
Push-Location $repoRoot
try {
    $env:ASPNETCORE_ENVIRONMENT = $Environment

    Write-Host "Starting CommsApp [$Environment] on http://localhost:$Port  (Ctrl+C to stop)" -ForegroundColor Cyan

    & dotnet run --project CommsApp --no-launch-profile --urls "http://localhost:$Port"

    # dotnet returns the app's exit code; surface a non-zero one to the caller / CI.
    if ($LASTEXITCODE -ne 0) {
        Write-Error "dotnet run exited with code $LASTEXITCODE"
        exit $LASTEXITCODE
    }
}
finally {
    Pop-Location
}
