#Requires -Version 7.4
[CmdletBinding()]
param([switch]$Status)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$logs = Join-Path $root 'artifacts/local-messaging'
$build = Join-Path $logs 'build'
$broker = 'tasktracker-rabbitmq'
$vhost = 'tasktracker_messaging'
$clam = 'tasktracker-clamav-1'
$apiHealth = 'https://localhost:7074/health'
$viteHome = 'http://localhost:5173/'
$workerHealth = 'http://127.0.0.1:9188/health/ready'
$started = [Collections.Generic.List[Diagnostics.Process]]::new()

. (Join-Path $PSScriptRoot 'LocalMessagingTools.ps1')

function Get-SecretsPath([string]$project) {
    $id = ([xml](Get-Content -Raw -LiteralPath (Join-Path $root "$project/$project.csproj"))).Project.PropertyGroup.UserSecretsId
    $file = Join-Path $env:APPDATA "Microsoft/UserSecrets/$id/secrets.json"
    if (!(Test-Path -LiteralPath $file)) { throw "Configure .NET User Secrets for $project." }
    $file
}

function Wait-For([scriptblock]$check, [string]$failure, [int]$seconds = 40) {
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        foreach ($process in $started) {
            if ($process.HasExited) { throw "A startup process exited with code $($process.ExitCode). $failure" }
        }
        if (& $check) { return }
        Start-Sleep -Milliseconds 500
    } while ($deadline.Elapsed.TotalSeconds -lt $seconds)
    throw $failure
}

function Test-Http([string]$url) {
    try { (Invoke-WebRequest $url -ConnectionTimeoutSeconds 2 -OperationTimeoutSeconds 2 -NoProxy).StatusCode -eq 200 }
    catch { $false }
}

function Get-Listener([int]$port, [string]$commandPattern) {
    $ids = @(Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique)
    if ($ids.Count -eq 0) { return }
    if ($ids.Count -ne 1) { throw "Port $port has multiple listener processes." }
    $record = Get-CimInstance Win32_Process -Filter "ProcessId=$($ids[0])" -OperationTimeoutSec 5
    $line = ([string]$record.CommandLine).Replace('/', '\')
    if ($line -notmatch ($rootPattern + $commandPattern)) {
        throw "Port $port belongs to PID $($ids[0]), which does not match this repository. Check the process and retry."
    }
    $process = Get-Process -Id $ids[0]
    if ($line -match '(?<assembly>[A-Z]:\\[^"]*?\\TaskTracker\.[\w.]+\.(?:dll|exe))(?=["\s]|$)') {
        $process | Add-Member NoteProperty AssemblyDirectory (Split-Path $Matches.assembly)
    }
    $process
}

function Get-Queue {
    $rows = Require-Tool docker @('exec',$broker,'rabbitmqctl','-q','list_queues','-p',$vhost,
        'name','messages_ready','messages_unacknowledged','consumers','--timeout','5') "Check RabbitMQ container '$broker' and vhost '$vhost'."
    foreach ($row in ($rows -split '\r?\n')) {
        if ($row -match '^tasktracker\.email\.invitation\.v1\s+(\d+)\s+(\d+)\s+(\d+)\s*$') {
            return [pscustomobject]@{ Ready = [int]$Matches[1]; Unacked = [int]$Matches[2]; Consumers = [int]$Matches[3] }
        }
    }
    [pscustomobject]@{ Ready = 0; Unacked = 0; Consumers = 0 }
}

function Start-Container([string]$name) {
    $container = Invoke-Tool docker @('inspect','--format','{{.State.Running}}',$name)
    if ($container.Code -ne 0) { throw "Local container '$name' is missing. See the Messaging Worker README for local infrastructure." }
    if ($container.Output -ne 'true') {
        Require-Tool docker @('start',$name) "Could not start local container '$name'." 30 | Out-Null
    }
}

function Show-Status {
    Write-Output "API $(Test-Http $apiHealth) | Vite $(Test-Http $viteHome) | Worker ready $(Test-Http $workerHealth)"
    try {
        $queue = Get-Queue
        Write-Output "RabbitMQ vhost $vhost | consumers $($queue.Consumers) | ready $($queue.Ready) | unacknowledged $($queue.Unacked)"
    }
    catch { Write-Warning $_.Exception.Message }
    try {
        $health = Require-Tool docker @('inspect','--format','{{.State.Health.Status}}',$clam) 'ClamAV container unavailable.'
        Write-Output "ClamAV $health"
    }
    catch { Write-Warning $_.Exception.Message }
    try {
        $nativePsql = Get-ChildItem "$env:ProgramFiles/PostgreSQL/*/bin/psql.exe" -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        $psql = if ($nativePsql) { $nativePsql.FullName } else {
            (Get-Command psql.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
        }
        if (!$psql) { throw 'Install the PostgreSQL command-line client or add psql.exe to PATH for the outbox report.' }
        $sql = @'
SELECT "InvitationId", "EventId", "DeliveryStatus", "AttemptCount", "DeliveryAttempt",
       "PublishedAtUtc" IS NOT NULL AS published, "NextAttemptAtUtc", "LastErrorCode",
       CASE WHEN "InvitationId" IN ({0}) AND "DeliveryStatus" = 'Pending' THEN 'quarantined'
            WHEN "DeliveryStatus" = 'Dead' THEN 'operator review'
            WHEN "LastErrorCode" IN ('smtp_retry','broker_publish_unconfirmed') AND "DeliveryStatus" = 'Pending' THEN 'retry'
            WHEN "DeliveryStatus" = 'Pending' THEN 'pending'
            ELSE 'settled' END AS disposition
FROM "BusinessOutboxMessages"
WHERE "DeliveryStatus" IN ('Pending','Dead') OR "InvitationId" IN ({0})
ORDER BY "InvitationId";
'@
        $ids = if ($held -eq 'none') { 'NULL' } else { $held }
        $envForQuery = @{
            PGHOST = [string]$database['Host']; PGPORT = '5432'; PGDATABASE = [string]$database['Database']
            PGUSER = [string]$database['Username']; PGPASSWORD = [string]$database['Password']; PGCONNECT_TIMEOUT = '3'
            PGOPTIONS = '-c statement_timeout=5000'
        }
        $result = Invoke-Tool $psql @('-X','-w','-P','pager=off','-v','ON_ERROR_STOP=1','-c',($sql -f $ids)) 10 $envForQuery
        if ($result.Code -ne 0) { throw 'PostgreSQL outbox query failed. Check the service, User Secrets and Business Outbox migration.' }
        Write-Output 'PostgreSQL reachable. Pending, failed and quarantined delivery rows:'
        Write-Output $result.Output
    }
    catch { Write-Warning $_.Exception.Message }
}

function Start-Native([string]$name, [string]$executable, [string[]]$arguments, [string]$directory, [hashtable]$environment) {
    $launch = @{
        FilePath = $executable; ArgumentList = $arguments; WorkingDirectory = $directory
        Environment = $environment; WindowStyle = 'Hidden'; PassThru = $true
        RedirectStandardOutput = Join-Path $logs "$name.log"
        RedirectStandardError = Join-Path $logs "$name.error.log"
    }
    try { $started.Add((Start-Process @launch)) }
    catch { throw "Could not start $name using '$executable'. $($_.Exception.Message)" }
}

function Assert-Fresh($process, [string[]]$projects, [string]$secretsPath) {
    if (!$process) { return }
    $failure = "$($process.ProcessName) PID $($process.Id) may have stale code or configuration. Stop that development process and rerun this launcher."
    if (!$process.AssemblyDirectory -or (Get-Item -LiteralPath $secretsPath).LastWriteTime -gt $process.StartTime) {
        throw $failure
    }
    foreach ($project in $projects) {
        $assembly = Get-Item -LiteralPath (Join-Path $process.AssemblyDirectory "$project.dll") -ErrorAction SilentlyContinue
        if (!$assembly) { continue }
        $changed = Get-ChildItem (Join-Path $root $project) -Recurse -File -Include '*.cs','*.csproj','appsettings*.json' |
            Where-Object {
                $since = if ($_.Extension -eq '.json') { $process.StartTime } else { $assembly.LastWriteTime }
                $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.LastWriteTime -gt $since
            } | Select-Object -First 1
        if ($changed) { throw $failure }
    }
    if (!$process.AssemblyDirectory.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        throw $failure
    }
}

function Start-Dotnet([string]$project, [hashtable]$extraEnvironment) {
    $directory = Join-Path $root $project
    $result = Invoke-Tool dotnet @('build',"$directory/$project.csproj",'--configuration','Debug',
        '--artifacts-path',$build,'--nologo') 180
    ($result.Output + $result.ErrorText) | Set-Content (Join-Path $logs "$project.build.log")
    if ($result.Code -ne 0) { throw "Build failed for $project. See $logs/$project.build.log." }
    $assembly = Join-Path $build "bin/$project/debug/$project.dll"
    $environment = @{
        DOTNET_ENVIRONMENT = 'Development'
        ASPNETCORE_ENVIRONMENT = 'Development'
        Logging__LogLevel__Microsoft__EntityFrameworkCore = 'Warning'
    } + $extraEnvironment
    $dotnet = (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
    Start-Native $project $dotnet @('"{0}"' -f $assembly) $directory $environment
}

$overrides = Get-ChildItem Env: | Where-Object Name -Match '^(TASKTRACKER_SECRETS_DIRECTORY|VITE_API_BASE_URL|ConnectionStrings__|RabbitMq__|Smtp__|MessagingWorker__)'
if ($overrides -and !$Status) { throw 'Clear messaging, database, SMTP and frontend URL environment overrides before using this launcher.' }
$apiSecrets = Get-SecretsPath 'TaskTracker.API'
$workerSecrets = Get-SecretsPath 'TaskTracker.Messaging.Worker'
$api = Get-Content -Raw -LiteralPath $apiSecrets | ConvertFrom-Json -AsHashtable
$worker = Get-Content -Raw -LiteralPath $workerSecrets | ConvertFrom-Json -AsHashtable
$database = [System.Data.Common.DbConnectionStringBuilder]::new()
$database.set_ConnectionString([string]$api['ConnectionStrings:PostgreSql'])
if ($database['Host'] -notin 'localhost','127.0.0.1','::1' -or [int]($database['Port'] ?? 5432) -ne 5432 -or
    $api['ConnectionStrings:PostgreSql'] -cne $worker['ConnectionStrings:PostgreSql']) {
    throw 'API and Worker User Secrets must specify the same native loopback PostgreSQL database.'
}
$held = $worker['MessagingWorker:DevelopmentInvitationQuarantine']
if ($held -cnotmatch '^(none|[1-9][0-9]*(,[1-9][0-9]*)*)$' -or
    $worker.Contains('MessagingWorker:DevelopmentDispatchAfterInvitationId')) {
    throw 'Configure the explicit Development invitation quarantine in Worker User Secrets. See the Worker README.'
}
if ($env:DOCKER_HOST -or (Require-Tool docker @('context','inspect','--format','{{.Endpoints.docker.Host}}') 'Docker context unavailable.') -notmatch '^npipe:') {
    throw 'Select a local Docker Desktop context before using native messaging.'
}
if ($Status) { Show-Status; return }
if ($worker['RabbitMq:Host'] -notin 'localhost','127.0.0.1','::1' -or $worker['RabbitMq:Port'] -ne 5672 -or
    $worker['RabbitMq:VirtualHost'] -ne $vhost -or !$worker['RabbitMq:Password']) {
    throw 'Configure the Worker User Secrets for the normal local RabbitMQ broker.'
}
foreach ($key in 'Smtp:Host','Smtp:Port','Smtp:User','Smtp:Pass','Smtp:FromEmail') {
    if (!$worker[$key] -or $worker[$key] -cne $api[$key]) { throw 'Configure the same SMTP settings in API and Worker User Secrets.' }
}

$mutex = [Threading.Mutex]::new($false, 'Local\TaskTracker.LocalMessaging.7074')
try {
    try { $locked = $mutex.WaitOne(0) }
    catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another local messaging startup is in progress.' }
    [void][IO.Directory]::CreateDirectory($logs)
    $rootPattern = [regex]::Escape($root.Replace('/', '\') + '\')
    $apiPattern = '.*\\TaskTracker\.API\.(exe|dll)(["\s]|$)'
    $apiProcess = Get-Listener 7074 $apiPattern
    $httpProcess = Get-Listener 5142 $apiPattern
    if ($httpProcess -and $httpProcess.Id -ne $apiProcess.Id) {
        throw "API PID $($httpProcess.Id) uses the HTTP-only profile. Stop it before starting HTTPS."
    }
    $workerProcess = Get-Listener 9188 '.*\\TaskTracker\.Messaging\.Worker\.(exe|dll)(["\s]|$)'
    $frontProcess = Get-Listener 5173 'tasktracker-client\\node_modules\\(\.bin\\.*vite|vite\\bin\\vite\.js)'
    $common = @('TaskTracker.Core','TaskTracker.DataAccess','TaskTracker.Entities','TaskTracker.Bussiness')
    Assert-Fresh $apiProcess ($common + 'TaskTracker.API') $apiSecrets
    Assert-Fresh $workerProcess ($common + 'TaskTracker.Messaging' + 'TaskTracker.Messaging.Worker') $workerSecrets

    if ((Invoke-Tool docker @('info','--format','{{.OSType}}')).Code -ne 0) {
        Require-Tool docker @('desktop','start','--timeout','75') 'Start Docker Desktop and retry.' 85 | Out-Null
    }
    if ((Require-Tool docker @('info','--format','{{.OSType}}') 'Docker Desktop unavailable.') -ne 'linux') {
        throw 'Switch Docker Desktop to Linux containers.'
    }
    $services = @(Get-Service 'postgresql*' -ErrorAction SilentlyContinue)
    if (!(Get-NetTCPConnection -State Listen -LocalPort 5432 -ErrorAction SilentlyContinue)) {
        if ($services.Count -ne 1) { throw 'Start native PostgreSQL on loopback port 5432.' }
        if ($services[0].Status -eq 'Stopped') {
            Require-Tool sc.exe @('start',$services[0].Name) "Start PostgreSQL service '$($services[0].Name)' from an authorized Windows session." | Out-Null
        }
        Wait-For { [bool](Get-NetTCPConnection -State Listen -LocalPort 5432 -ErrorAction SilentlyContinue) } 'PostgreSQL did not listen on port 5432. Check its service log.'
    }
    if ((Invoke-Tool docker @('inspect','--format','{{.State.Running}}',$clam)).Code -ne 0) {
        Require-Tool docker @('compose','-p','tasktracker','up','-d','--no-deps','clamav') 'Could not provision ClamAV from compose.yaml.' 90 | Out-Null
    }
    Start-Container $clam
    Start-Container $broker
    Wait-For { (Invoke-Tool docker @('exec',$broker,'rabbitmq-diagnostics','-q','check_port_listener','5672') 8).Code -eq 0 } "RabbitMQ in '$broker' did not open its AMQP port. Check Docker logs."
    Wait-For { (Invoke-Tool docker @('inspect','--format','{{.State.Health.Status}}',$clam)).Output -eq 'healthy' } "ClamAV in '$clam' is unhealthy. Check its signature and startup logs." 75
    $queue = Get-Queue
    if ($queue.Consumers -gt 1 -or ($queue.Consumers -gt 0 -and !$workerProcess)) {
        throw 'Unexpected invitation consumers on the local broker. Stop the extra Worker instances.'
    }

    if (!$apiProcess) {
        Require-Tool dotnet @('dev-certs','https','--check','--trust') 'Trust the .NET HTTPS development certificate first.' 15 | Out-Null
        Start-Dotnet 'TaskTracker.API' @{ ASPNETCORE_URLS = 'https://localhost:7074;http://localhost:5142' }
    }
    Wait-For { Test-Http $apiHealth } "The API is unhealthy. Verify PostgreSQL credentials, migrations and $logs/TaskTracker.API.log."
    if (!$frontProcess) {
        $client = Join-Path $root 'tasktracker-client'
        $vite = Join-Path $client 'node_modules/vite/bin/vite.js'
        if (!(Test-Path $vite)) { throw 'Install frontend dependencies with npm ci in tasktracker-client.' }
        $arguments = @(('"{0}"' -f $vite),'--host','localhost','--port','5173','--strictPort')
        $node = (Get-Command node.exe -CommandType Application | Select-Object -First 1).Source
        Start-Native frontend $node $arguments $client @{ VITE_API_BASE_URL = 'https://localhost:7074/api' }
    }
    Wait-For { Test-Http $viteHome } "Vite did not respond on port 5173. See $logs/frontend.error.log."
    $clientConfig = (Invoke-WebRequest "$($viteHome)src/api/axiosClient.ts" -ConnectionTimeoutSeconds 2 -OperationTimeoutSeconds 3 -NoProxy).Content
    if ($clientConfig -notmatch 'https://localhost:7074/api' -or
        $clientConfig -match '"VITE_API_BASE_URL"\s*:\s*"(?!https://localhost:7074/api")') {
        throw 'Vite does not target the normal HTTPS API. Stop it, clear VITE_API_BASE_URL and retry.'
    }
    if (!$workerProcess) { Start-Dotnet 'TaskTracker.Messaging.Worker' @{} }
    Wait-For {
        if (!(Test-Http $workerHealth)) { return $false }
        $queue = Get-Queue
        if ($queue.Consumers -gt 1) { throw "Found $($queue.Consumers) invitation consumers in '$vhost'. Stop the extra Worker instances." }
        $queue.Consumers -eq 1
    } "The Messaging Worker or its invitation consumer is unready. Check $logs/TaskTracker.Messaging.Worker.log, vhost '$vhost' and the outbox schema."
    Write-Output 'Normal local stack ready. Vite http://localhost:5173 | API https://localhost:7074 | Worker http://127.0.0.1:9188 | invitation consumers 1'
}
catch {
    foreach ($process in $started) {
        if (!$process.HasExited) { $process.Kill($true) }
    }
    throw
}
finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
    foreach ($process in $started) { $process.Dispose() }
}
