<#
.SYNOPSIS
  Picks free host ports for the local stack and records them in the repository .env file.
.DESCRIPTION
  Checks OS listeners, Docker-published ports and Windows excluded port ranges.
  A port already stored in the file is kept while it is free or held by this stack's own container.
  Only the *_HOST_PORT lines are written; every other line of the file is preserved as-is and never printed.
  Never stops a process or a container.
#>
[CmdletBinding()]
param(
    [string]$EnvFile = (Join-Path $PSScriptRoot '..\..\..\.env')
)

$ErrorActionPreference = 'Stop'
$MaxAttempts = 50
$EnvFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($EnvFile)

$Targets = @(
    @{ Key = 'KAFKA_HOST_PORT'; Candidate = 29092; Container = 'market-terminal-kafka' }
    @{ Key = 'REDIS_HOST_PORT'; Candidate = 16379; Container = 'market-terminal-redis' }
    @{ Key = 'POSTGRES_HOST_PORT'; Candidate = 15432; Container = 'market-terminal-postgres' }
    @{ Key = 'WEB_HOST_PORT'; Candidate = 18080; Container = 'market-terminal-web' }
    @{ Key = 'KAFKA_UI_HOST_PORT'; Candidate = 18081; Container = 'market-terminal-kafka-ui' }
    @{ Key = 'REDIS_UI_HOST_PORT'; Candidate = 15540; Container = 'market-terminal-redisinsight' }
    @{ Key = 'OTEL_GRPC_HOST_PORT'; Candidate = 14317; Container = 'market-terminal-otel-collector' }
    @{ Key = 'PROMETHEUS_HOST_PORT'; Candidate = 19090; Container = 'market-terminal-prometheus' }
    @{ Key = 'GRAFANA_HOST_PORT'; Candidate = 13000; Container = 'market-terminal-grafana' }
    @{ Key = 'JAEGER_UI_HOST_PORT'; Candidate = 16686; Container = 'market-terminal-jaeger' }
)

function Get-ListeningPorts {
    Get-NetTCPConnection -State Listen | ForEach-Object { [int]$_.LocalPort }
}

function Get-ExcludedPorts {
    $output = netsh interface ipv4 show excludedportrange protocol=tcp
    foreach ($line in $output) {
        if ($line -cmatch '^\s*(\d+)\s+(\d+)') {
            [int]$Matches[1]..[int]$Matches[2]
        }
    }
}

function Get-DockerPorts {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        Write-Warning 'docker was not found; only OS listeners are checked.'
        return
    }
    $lines = docker ps --format "{{.Names}}`t{{.Ports}}"
    if ($LASTEXITCODE -ne 0) {
        throw 'docker ps failed. Start Docker Desktop and run the script again.'
    }
    foreach ($line in $lines) {
        $name, $published = $line -split "`t", 2
        foreach ($match in [regex]::Matches([string]$published, ':(\d+)(?:-(\d+))?->')) {
            $first = [int]$match.Groups[1].Value
            $last = if ($match.Groups[2].Success) { [int]$match.Groups[2].Value } else { $first }
            foreach ($port in $first..$last) {
                [pscustomobject]@{ Container = $name; Port = $port }
            }
        }
    }
}

function Read-EnvPorts([string]$Path) {
    $values = @{}
    if (Test-Path $Path) {
        foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
            # Case-sensitive on purpose: -match folds case with the current culture, and tr-TR maps I to ı.
            if ($line -cmatch '^\s*([A-Z_]+_HOST_PORT)\s*=\s*(\d+)\s*$') {
                $values[$Matches[1]] = [int]$Matches[2]
            }
        }
    }
    $values
}

function Write-EnvPorts([string]$Path, [hashtable]$Chosen) {
    $lines = [System.Collections.Generic.List[string]]::new()
    if (Test-Path $Path) {
        $lines.AddRange([System.IO.File]::ReadAllLines($Path))
    }
    foreach ($key in $Chosen.Keys) {
        $entry = "$key=$($Chosen[$key])"
        $index = -1
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -cmatch "^\s*$key\s*=") { $index = $i; break }
        }
        if ($index -ge 0) { $lines[$index] = $entry } else { $lines.Add($entry) }
    }
    $utf8NoBom = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllText($Path, (($lines -join "`n") + "`n"), $utf8NoBom)
}

$taken = [System.Collections.Generic.HashSet[int]]::new()
foreach ($port in @(Get-ListeningPorts) + @(Get-ExcludedPorts)) { [void]$taken.Add($port) }
$dockerPorts = @(Get-DockerPorts)
foreach ($entry in $dockerPorts) { [void]$taken.Add($entry.Port) }

$existing = Read-EnvPorts $EnvFile
$chosen = @{}
$reserved = [System.Collections.Generic.HashSet[int]]::new()

foreach ($target in $Targets) {
    $ownPorts = @($dockerPorts | Where-Object Container -ceq $target.Container | ForEach-Object Port)
    $current = $existing[$target.Key]
    if ($current -and -not $reserved.Contains($current) -and (-not $taken.Contains($current) -or $ownPorts -contains $current)) {
        $chosen[$target.Key] = $current
    }
    else {
        $port = $target.Candidate
        $attempts = 0
        while ($taken.Contains($port) -or $reserved.Contains($port)) {
            $attempts++
            if ($attempts -ge $MaxAttempts) {
                throw "No free port found for $($target.Key) in $($target.Candidate)..$($port)."
            }
            $port++
        }
        $chosen[$target.Key] = $port
    }
    [void]$reserved.Add($chosen[$target.Key])
}

$changed = @($Targets | Where-Object { $existing[$_.Key] -ne $chosen[$_.Key] })
if ($changed.Count -gt 0) {
    Write-EnvPorts $EnvFile $chosen
    Write-Host "Updated $EnvFile"
}
else {
    Write-Host "$EnvFile already holds usable ports; file left untouched."
}
foreach ($target in $Targets) {
    Write-Host ("  {0}={1}" -f $target.Key, $chosen[$target.Key])
}
