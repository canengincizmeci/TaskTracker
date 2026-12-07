#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$EnvFile, [switch]$TemplateOnly, [string]$ComposeFile)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$envPath = (Resolve-Path -LiteralPath $EnvFile).Path
$compose = if ($ComposeFile) { (Resolve-Path -LiteralPath $ComposeFile).Path } else { Join-Path $repo 'compose.production.yaml' }
$args = @('compose','--env-file',$envPath,'-f',$compose,'--profile','migration','--profile','workers','config')
if ($TemplateOnly) {
    docker @args --quiet
    if ($LASTEXITCODE) { throw 'Production Compose template did not validate.' }
    return
}
$rendered = docker @args --format json 2>$null
if ($LASTEXITCODE) { throw 'Production Compose configuration did not validate.' }
$config = ($rendered -join "`n") | ConvertFrom-Json -AsHashtable
$services = $config.services
foreach ($name in @('db','rabbitmq','clamav','migrate','api','messaging','analytics','client')) {
    if (!$services.Contains($name)) { throw "Missing service $name." }
    if ($name -ne 'client' -and $services[$name].ports) { throw "$name publishes an internal port." }
    if ($name -ne 'migrate' -and !$services[$name].healthcheck.test) { throw "$name has no health check." }
}
if (@($services.client.ports).Count -ne 1 -or $services.client.ports[0].host_ip -ne '127.0.0.1') {
    throw 'Client port must be loopback-only.'
}
foreach ($name in @('database','broker')) {
    if (!$config.networks[$name].internal) { throw "Network $name must be internal." }
}
foreach ($volume in @('postgres_data','rabbitmq_data','task_files','clamav_data')) {
    if (!$config.volumes.Contains($volume)) { throw "Missing persistent volume $volume." }
}
if ($services.analytics.networks.Count -ne 1 -or !$services.analytics.networks.Contains('database') -or
    $services.api.networks.Contains('broker') -or !$services.api.networks.Contains('mail_egress') -or
    !$services.messaging.networks.Contains('mail_egress') -or
    $services.messaging.environment.RabbitMq__VirtualHost -cne 'tasktracker_business' -or
    $services.messaging.environment.RabbitMq__Username -cne 'tasktracker_messaging' -or
    $services.messaging.environment.MessagingWorker__DevelopmentDispatchAfterInvitationId) {
    throw 'Worker network, vhost or configuration separation failed.'
}

function Read-Mount([string]$service, [string]$target) {
    $mount = @($services[$service].volumes | Where-Object target -CEQ $target)
    if ($mount.Count -ne 1 -or $mount[0].type -ne 'bind' -or !$mount[0].read_only -or
        !(Test-Path -LiteralPath $mount[0].source)) { throw "Missing protected bind mount for $service." }
    $mount[0].source
}
function Read-Secrets([string]$service, [string[]]$keys) {
    $directory = Read-Mount $service '/run/tasktracker-secrets'
    $onDisk = @(Get-ChildItem -LiteralPath $directory -File -Force | Select-Object -ExpandProperty Name)
    if (Compare-Object $keys $onDisk -CaseSensitive) { throw "Unexpected secret files for $service." }
    $values = @{}
    foreach ($key in $keys) {
        $values[$key] = (Get-Content -LiteralPath (Join-Path $directory $key) -Raw).TrimEnd("`r", "`n")
        if ([string]::IsNullOrWhiteSpace($values[$key])) { throw "Missing value for $service/$key." }
    }
    $values
}
function Read-Database([hashtable]$values, [string]$key) {
    try {
        $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
        $connection.set_ConnectionString($values[$key])
    } catch { throw "Invalid database configuration for $key." }
    if ($connection['Host'] -cne 'db' -or [int]($connection['Port'] ?? 5432) -ne 5432 -or
        !$connection['Database'] -or !$connection['Username'] -or !$connection['Password']) {
        throw "Database configuration $key must use the private Compose endpoint and a dedicated login."
    }
    $connection
}
$api = Read-Secrets api @('ConnectionStrings__PostgreSql','TokenOptions__SecurityKey','PasswordRecovery__HmacSecret','Smtp__User','Smtp__Pass')
$migration = Read-Secrets migrate @('ConnectionStrings__PostgreSql')
$messaging = Read-Secrets messaging @('ConnectionStrings__PostgreSql','RabbitMq__Password','Smtp__User','Smtp__Pass')
$analytics = Read-Secrets analytics @('ConnectionStrings__AnalyticsSource','ConnectionStrings__AnalyticsTarget')
$connections = @((Read-Database $api 'ConnectionStrings__PostgreSql'), (Read-Database $migration 'ConnectionStrings__PostgreSql'),
    (Read-Database $messaging 'ConnectionStrings__PostgreSql'), (Read-Database $analytics 'ConnectionStrings__AnalyticsSource'),
    (Read-Database $analytics 'ConnectionStrings__AnalyticsTarget'))
if (@($connections | ForEach-Object { $_['Username'] } | Sort-Object -Unique).Count -ne 5 -or
    @($connections | Where-Object { $_['Username'] -ieq $services.db.environment.POSTGRES_USER }).Count -ne 0 -or
    @($connections[0..3] | Where-Object { $_['Database'] -cne $services.db.environment.POSTGRES_DB }).Count -ne 0 -or
    $connections[4]['Database'] -ceq $connections[0]['Database']) { throw 'Database ownership or database separation failed.' }
if ($api['TokenOptions__SecurityKey'].Length -lt 32 -or $api['PasswordRecovery__HmacSecret'].Length -lt 32) {
    throw 'API signing and HMAC secrets must be at least 32 characters.'
}
$smtp = $services.messaging.environment
$smtpPort = 0
$sender = $null
if (!$smtp.Smtp__Host -or $smtp.Smtp__Host -match '^(localhost|mailpit|127\.|::1)|\.invalid$' -or
    ![int]::TryParse($smtp.Smtp__Port, [ref]$smtpPort) -or $smtpPort -le 0 -or $smtpPort -gt 65535 -or $smtpPort -eq 465 -or
    ![Net.Mail.MailAddress]::TryCreate($smtp.Smtp__FromEmail, [ref]$sender)) {
    throw 'Production SMTP needs a real sender and a STARTTLS submission endpoint.'
}
$null = Read-Mount db '/run/secrets/postgres_password'
$null = Read-Mount client '/etc/nginx/tasktracker-trust'
$definitionsPath = Read-Mount rabbitmq '/run/tasktracker-rabbit/definitions.json'
try { $definitions = Get-Content -LiteralPath $definitionsPath -Raw | ConvertFrom-Json -AsHashtable }
catch { throw 'RabbitMQ definitions file is invalid.' }
$users = @($definitions.users)
$worker = @($users | Where-Object name -CEQ 'tasktracker_messaging')
$admin = @($users | Where-Object { 'administrator' -in $_.tags })
if ($worker.Count -ne 1 -or $worker[0].tags.Count -ne 0 -or $admin.Count -ne 1 -or
    @($users | Where-Object name -EQ 'guest').Count -gt 0 -or
    @($definitions.vhosts | Where-Object name -CEQ 'tasktracker_business').Count -ne 1) { throw 'RabbitMQ user or vhost separation failed.' }
$permissions = @($definitions.permissions | Where-Object user -CEQ 'tasktracker_messaging')
$resourcePattern = '^tasktracker[.](events|email[.](dead|invitation[.](v1|dlq)))$'
if ($permissions.Count -ne 1 -or $permissions[0].vhost -cne 'tasktracker_business' -or
    @('read','write','configure' | Where-Object { $permissions[0][$_] -cne $resourcePattern }).Count -gt 0) {
    throw 'RabbitMQ worker permissions do not match the invitation topology.'
}
try {
    $encoded = [Convert]::FromBase64String($worker[0].password_hash)
    $hash = [Security.Cryptography.SHA256]::HashData([byte[]]($encoded[0..3] + [Text.Encoding]::UTF8.GetBytes($messaging['RabbitMq__Password'])))
    $stored = [Convert]::ToBase64String([byte[]]($encoded[4..35]))
    $adminHash = [Convert]::FromBase64String($admin[0].password_hash)
    $adminMatch = [Security.Cryptography.SHA256]::HashData([byte[]]($adminHash[0..3] + [Text.Encoding]::UTF8.GetBytes($messaging['RabbitMq__Password'])))
    if ($encoded.Length -ne 36 -or $adminHash.Length -ne 36 -or
        $worker[0].hashing_algorithm -cne 'rabbit_password_hashing_sha256' -or
        $admin[0].hashing_algorithm -cne 'rabbit_password_hashing_sha256' -or
        [Convert]::ToBase64String($hash) -cne $stored -or
        [Convert]::ToBase64String($adminMatch) -ceq [Convert]::ToBase64String([byte[]]($adminHash[4..35]))) { throw 'Hash mismatch' }
} catch { throw 'RabbitMQ credential definitions are invalid or do not match their isolated roles.' }
'Production configuration passed. This is an offline check.'
