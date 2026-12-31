#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$EnvFile, [switch]$TemplateOnly, [string]$ComposeFile)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$envPath = (Resolve-Path -LiteralPath $EnvFile).Path
$compose = if ($ComposeFile) { (Resolve-Path -LiteralPath $ComposeFile).Path } else { Join-Path $repo 'compose.production.yaml' }
$args = @('compose','--env-file',$envPath,'-f',$compose,'--profile','migration','--profile','workers','--profile','ml','config')
if ($TemplateOnly) {
    docker @args --quiet
    if ($LASTEXITCODE) { throw 'Production Compose template did not validate.' }
    return
}
$rendered = docker @args --format json 2>$null
if ($LASTEXITCODE) { throw 'Production Compose configuration did not validate.' }
$config = ($rendered -join "`n") | ConvertFrom-Json -AsHashtable
$services = $config.services
foreach ($name in @('db','rabbitmq','clamav','migrate','api','messaging','analytics','client','product-analytics-db','product-analytics-migrate','product-analytics-worker','ml')) {
    if (!$services.Contains($name)) { throw "Missing service $name." }
    if ($name -ne 'client' -and $services[$name].ports) { throw "$name publishes an internal port." }
    if ($name -notin @('migrate','product-analytics-migrate') -and !$services[$name].healthcheck.test) { throw "$name has no health check." }
}
if (@($services.client.ports).Count -ne 1 -or $services.client.ports[0].host_ip -ne '127.0.0.1') {
    throw 'Client port must be loopback-only.'
}
foreach ($name in @('database','product_analytics_db','broker','ml_inference')) {
    if (!$config.networks[$name].internal) { throw "Network $name must be internal." }
}
foreach ($volume in @('postgres_data','product_analytics_data','rabbitmq_data','task_files','clamav_data')) {
    if (!$config.volumes.Contains($volume)) { throw "Missing persistent volume $volume." }
}
if ($services.analytics.networks.Count -ne 1 -or !$services.analytics.networks.Contains('database') -or
    $services.api.networks.Contains('broker') -or !$services.api.networks.Contains('mail_egress') -or
    !$services.messaging.networks.Contains('mail_egress') -or
    $services.messaging.environment.RabbitMq__VirtualHost -cne 'tasktracker_business' -or
    $services.messaging.environment.RabbitMq__Username -cne 'tasktracker_messaging' -or
    $services.messaging.environment.MessagingWorker__DevelopmentDispatchAfterInvitationId -or
    $services['product-analytics-worker'].networks.Contains('edge') -or
    $services['product-analytics-worker'].networks.Contains('mail_egress') -or
    $services['product-analytics-worker'].environment.RabbitMq__VirtualHost -cne 'tasktracker_business' -or
    $services['product-analytics-worker'].environment.RabbitMq__Username -cne 'tasktracker_product_analytics') {
    throw 'Worker network, vhost or configuration separation failed.'
}
if ($services.ml.networks.Count -ne 1 -or !$services.ml.networks.Contains('ml_inference') -or
    !$services.api.networks.Contains('ml_inference') -or
    $services.ml.read_only -ne $true -or
    $services.api.environment.MlPrediction__BaseUrl -cne 'http://ml:8001') {
    throw 'ML service network isolation or read-only configuration failed.'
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
function Read-Database([hashtable]$values, [string]$key, [string]$expectedHost = 'db') {
    try {
        $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
        $connection.set_ConnectionString($values[$key])
    } catch { throw "Invalid database configuration for $key." }
    if ($connection['Host'] -cne $expectedHost -or [int]($connection['Port'] ?? 5432) -ne 5432 -or
        !$connection['Database'] -or !$connection['Username'] -or !$connection['Password']) {
        throw "Database configuration $key must use private Compose endpoint '$expectedHost' and a dedicated login."
    }
    $connection
}
$api = Read-Secrets api @('ConnectionStrings__PostgreSql','ConnectionStrings__ProductAnalyticsPostgreSql','TokenOptions__SecurityKey','PasswordRecovery__HmacSecret','ProductAnalytics__PseudonymizationSecret','Smtp__User','Smtp__Pass')
$migration = Read-Secrets migrate @('ConnectionStrings__PostgreSql')
$messaging = Read-Secrets messaging @('ConnectionStrings__PostgreSql','RabbitMq__Password','Smtp__User','Smtp__Pass')
$analytics = Read-Secrets analytics @('ConnectionStrings__AnalyticsSource','ConnectionStrings__AnalyticsTarget')
$paMigration = Read-Secrets 'product-analytics-migrate' @('ConnectionStrings__ProductAnalyticsPostgreSql')
$paWorker = Read-Secrets 'product-analytics-worker' @('ConnectionStrings__OperationalPostgreSql','ConnectionStrings__ProductAnalyticsPostgreSql','RabbitMq__Password')

$connections = @(
    (Read-Database $api 'ConnectionStrings__PostgreSql'),
    (Read-Database $migration 'ConnectionStrings__PostgreSql'),
    (Read-Database $messaging 'ConnectionStrings__PostgreSql'),
    (Read-Database $analytics 'ConnectionStrings__AnalyticsSource'),
    (Read-Database $analytics 'ConnectionStrings__AnalyticsTarget'),
    (Read-Database $paWorker 'ConnectionStrings__OperationalPostgreSql')
)
if (@($connections | ForEach-Object { $_['Username'] } | Sort-Object -Unique).Count -ne 6 -or
    @($connections | Where-Object { $_['Username'] -ieq $services.db.environment.POSTGRES_USER }).Count -ne 0 -or
    @($connections[0,1,2,3,5] | Where-Object { $_['Database'] -cne $services.db.environment.POSTGRES_DB }).Count -ne 0 -or
    $connections[4]['Database'] -ceq $connections[0]['Database']) { throw 'Database ownership or database separation failed.' }

$paConnections = @(
    (Read-Database $api 'ConnectionStrings__ProductAnalyticsPostgreSql' 'product-analytics-db'),
    (Read-Database $paMigration 'ConnectionStrings__ProductAnalyticsPostgreSql' 'product-analytics-db'),
    (Read-Database $paWorker 'ConnectionStrings__ProductAnalyticsPostgreSql' 'product-analytics-db')
)
if (@($paConnections | ForEach-Object { $_['Username'] } | Sort-Object -Unique).Count -ne 3 -or
    @($paConnections | Where-Object { $_['Username'] -ieq $services['product-analytics-db'].environment.POSTGRES_USER }).Count -ne 0 -or
    @($paConnections | Where-Object { $_['Database'] -cne $services['product-analytics-db'].environment.POSTGRES_DB }).Count -ne 0) {
    throw 'Product Analytics database ownership or role separation failed.'
}

if ($api['TokenOptions__SecurityKey'].Length -lt 64 -or
    $api['PasswordRecovery__HmacSecret'].Length -lt 32 -or
    $api['ProductAnalytics__PseudonymizationSecret'].Length -lt 32 -or
    $api['ProductAnalytics__PseudonymizationSecret'] -ceq 'dev-product-analytics-hmac-secret-change-in-production' -or
    $api['ProductAnalytics__PseudonymizationSecret'] -ceq 'tasktracker-default-pa-pseudonym-key') {
    throw 'API signing (64+ chars) and HMAC secrets (32+ chars, non-default) failed validation.'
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
$null = Read-Mount 'product-analytics-db' '/run/secrets/product_analytics_postgres_password'
$null = Read-Mount client '/etc/nginx/tasktracker-trust'
$null = Read-Mount ml '/app/artifacts'
$definitionsPath = Read-Mount rabbitmq '/run/tasktracker-rabbit/definitions.json'
try { $definitions = Get-Content -LiteralPath $definitionsPath -Raw | ConvertFrom-Json -AsHashtable }
catch { throw 'RabbitMQ definitions file is invalid.' }
$users = @($definitions.users)
$worker = @($users | Where-Object name -CEQ 'tasktracker_messaging')
$paRabbitWorker = @($users | Where-Object name -CEQ 'tasktracker_product_analytics')
$admin = @($users | Where-Object { 'administrator' -in $_.tags })
if ($worker.Count -ne 1 -or $worker[0].tags.Count -ne 0 -or
    $paRabbitWorker.Count -ne 1 -or $paRabbitWorker[0].tags.Count -ne 0 -or
    $admin.Count -ne 1 -or
    @($users | Where-Object name -EQ 'guest').Count -gt 0 -or
    @($definitions.vhosts | Where-Object name -CEQ 'tasktracker_business').Count -ne 1) { throw 'RabbitMQ user or vhost separation failed.' }
$permissions = @($definitions.permissions | Where-Object user -CEQ 'tasktracker_messaging')
$resourcePattern = '^tasktracker[.](events|email[.](dead|invitation[.](v1|dlq)))$'
if ($permissions.Count -ne 1 -or $permissions[0].vhost -cne 'tasktracker_business' -or
    @('read','write','configure' | Where-Object { $permissions[0][$_] -cne $resourcePattern }).Count -gt 0) {
    throw 'RabbitMQ worker permissions do not match the invitation topology.'
}
$paPermissions = @($definitions.permissions | Where-Object user -CEQ 'tasktracker_product_analytics')
$paResourcePattern = '^tasktracker[.]product_analytics([.](dead|dlq|ingest[.]v1))?$'
if ($paPermissions.Count -ne 1 -or $paPermissions[0].vhost -cne 'tasktracker_business' -or
    @('read','write','configure' | Where-Object { $paPermissions[0][$_] -cne $paResourcePattern }).Count -gt 0) {
    throw 'RabbitMQ Product Analytics worker permissions do not match the Product Analytics topology.'
}
function Test-RabbitHash([hashtable]$userRecord, [string]$password) {
    $encoded = [Convert]::FromBase64String($userRecord.password_hash)
    if ($encoded.Length -ne 36 -or $userRecord.hashing_algorithm -cne 'rabbit_password_hashing_sha256') { return $false }
    $hash = [Security.Cryptography.SHA256]::HashData([byte[]]($encoded[0..3] + [Text.Encoding]::UTF8.GetBytes($password)))
    $stored = [Convert]::ToBase64String([byte[]]($encoded[4..35]))
    [Convert]::ToBase64String($hash) -ceq $stored
}
try {
    if (!(Test-RabbitHash $worker[0] $messaging['RabbitMq__Password']) -or
        !(Test-RabbitHash $paRabbitWorker[0] $paWorker['RabbitMq__Password']) -or
        (Test-RabbitHash $admin[0] $messaging['RabbitMq__Password']) -or
        (Test-RabbitHash $admin[0] $paWorker['RabbitMq__Password']) -or
        (Test-RabbitHash $worker[0] $paWorker['RabbitMq__Password'])) { throw 'Hash mismatch' }
} catch { throw 'RabbitMQ credential definitions are invalid or do not match their isolated roles.' }
'Production configuration passed. This is an offline check.'
