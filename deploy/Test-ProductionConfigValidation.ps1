#Requires -Version 7.4
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path $PSScriptRoot
$validator = Join-Path $PSScriptRoot 'Validate-ProductionConfig.ps1'
$composeSource = Join-Path $repo 'compose.production.yaml'

$tempRoot = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ("tt-cfg-val-" + [Guid]::NewGuid().ToString('N').Substring(0, 10)))

function New-Secret {
    [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
}

function Get-RabbitHash([string]$secret) {
    $salt = [Security.Cryptography.RandomNumberGenerator]::GetBytes(4)
    $hash = [Security.Cryptography.SHA256]::HashData([byte[]]($salt + [Text.Encoding]::UTF8.GetBytes($secret)))
    [Convert]::ToBase64String([byte[]]($salt + $hash))
}

function Write-SecretDir([string]$root, [string]$name, [hashtable]$entries) {
    $dir = New-Item -ItemType Directory -Path (Join-Path $root $name)
    foreach ($k in $entries.Keys) {
        Set-Content -LiteralPath (Join-Path $dir.FullName $k) -Value $entries[$k] -NoNewline
    }
    $dir.FullName.Replace('\', '/')
}

function Assert-ValidatorFails([string]$caseName, [string]$envPath, [string]$composePath = '') {
    $threw = $false
    try {
        if ([string]::IsNullOrWhiteSpace($composePath)) {
            & $validator -EnvFile $envPath | Out-Null
        } else {
            & $validator -EnvFile $envPath -ComposeFile $composePath | Out-Null
        }
    } catch {
        $threw = $true
        Write-Output "PASS negative [$caseName]: rejected ($($_.Exception.Message))"
    }
    if (-not $threw) {
        throw "Negative validation case '$caseName' unexpectedly passed."
    }
}

try {
    $r = $tempRoot.FullName
    $dbAdminPw = New-Secret
    $rabbitAdminPw = New-Secret
    $rabbitWorkerPw = New-Secret

    $dbPwFile = Join-Path $r 'postgres-bootstrap-password'
    Set-Content -LiteralPath $dbPwFile -Value $dbAdminPw -NoNewline

    $trustDir = New-Item -ItemType Directory -Path (Join-Path $r 'proxy-trust')

    $apiDir = Write-SecretDir $r 'api-secrets' @{
        ConnectionStrings__PostgreSql   = "Host=db;Database=tasktracker;Username=tasktracker_api;Password=$(New-Secret)"
        TokenOptions__SecurityKey       = New-Secret
        PasswordRecovery__HmacSecret    = New-Secret
        Smtp__User                      = 'synthetic-api-user'
        Smtp__Pass                      = New-Secret
    }
    $migDir = Write-SecretDir $r 'migration-secrets' @{
        ConnectionStrings__PostgreSql   = "Host=db;Database=tasktracker;Username=tasktracker_migrator;Password=$(New-Secret)"
    }
    $msgDir = Write-SecretDir $r 'messaging-secrets' @{
        ConnectionStrings__PostgreSql   = "Host=db;Database=tasktracker;Username=tasktracker_messaging;Password=$(New-Secret)"
        RabbitMq__Password              = $rabbitWorkerPw
        Smtp__User                      = 'synthetic-msg-user'
        Smtp__Pass                      = New-Secret
    }
    $anaDir = Write-SecretDir $r 'analytics-secrets' @{
        ConnectionStrings__AnalyticsSource = "Host=db;Database=tasktracker;Username=tasktracker_analytics_source;Password=$(New-Secret)"
        ConnectionStrings__AnalyticsTarget = "Host=db;Database=tasktracker_analytics;Username=tasktracker_analytics_target;Password=$(New-Secret)"
    }

    $defs = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'rabbitmq/definitions.example.json') -Raw | ConvertFrom-Json
    $defs.users[0].password_hash = Get-RabbitHash $rabbitAdminPw
    $defs.users[1].password_hash = Get-RabbitHash $rabbitWorkerPw
    $defsFile = Join-Path $r 'rabbitmq-definitions.json'
    $defs | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $defsFile

    $envFile = Join-Path $r 'production.env'
    $baseEnv = @"
TASKTRACKER_HOSTNAME=tasks.ci-synthetic.example
TASKTRACKER_EDGE_PORT=8080
TASKTRACKER_EDGE_SUBNET=172.30.40.0/28
TASKTRACKER_CLIENT_PROXY_IP=172.30.40.3
POSTGRES_DB=tasktracker
POSTGRES_ADMIN_USER=postgres
TASKTRACKER_DB_ADMIN_PASSWORD_FILE=$($dbPwFile.Replace('\','/'))
TASKTRACKER_API_SECRETS_DIR=$apiDir
TASKTRACKER_MIGRATION_SECRETS_DIR=$migDir
TASKTRACKER_MESSAGING_SECRETS_DIR=$msgDir
TASKTRACKER_ANALYTICS_SECRETS_DIR=$anaDir
TASKTRACKER_RABBITMQ_DEFINITIONS_FILE=$($defsFile.Replace('\','/'))
TASKTRACKER_PROXY_TRUST_DIR=$($trustDir.FullName.Replace('\','/'))
SMTP_HOST=smtp.ci-synthetic.example
SMTP_PORT=587
SMTP_FROM_EMAIL=noreply@ci-synthetic.example
TASKFILES_ENABLE_DISCUSSION_UPLOADS=false
TASKFILES_ENABLE_SUBTASK_SUBMISSION_UPLOADS=false
"@
    Set-Content -LiteralPath $envFile -Value $baseEnv

    # 1. Positive full validation
    $positiveOutput = & $validator -EnvFile $envFile
    Write-Output "PASS positive: $positiveOutput"

    # 2. Negative: Missing worker credential (RabbitMq__Password)
    $msgSecretFile = Join-Path $msgDir 'RabbitMq__Password'
    $savedMsgSecret = Get-Content -LiteralPath $msgSecretFile -Raw
    Remove-Item -LiteralPath $msgSecretFile
    try {
        Assert-ValidatorFails 'missing-worker-credential' $envFile
    } finally {
        Set-Content -LiteralPath $msgSecretFile -Value $savedMsgSecret -NoNewline
    }

    # 3. Negative: RabbitMQ definitions hash mismatch
    $savedDefs = Get-Content -LiteralPath $defsFile -Raw
    $badDefs = $savedDefs | ConvertFrom-Json
    $badDefs.users[1].password_hash = Get-RabbitHash (New-Secret)
    $badDefs | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $defsFile
    try {
        Assert-ValidatorFails 'rabbitmq-hash-mismatch' $envFile
    } finally {
        Set-Content -LiteralPath $defsFile -Value $savedDefs -NoNewline
    }

    # 4. Negative: Invalid SMTP host (.invalid)
    $badSmtpEnv = Join-Path $r 'bad-smtp.env'
    Set-Content -LiteralPath $badSmtpEnv -Value ($baseEnv -replace 'SMTP_HOST=smtp\.ci-synthetic\.example', 'SMTP_HOST=smtp.example.invalid')
    Assert-ValidatorFails 'invalid-smtp-host' $badSmtpEnv

    # 5. Negative: Publicly exposed RabbitMQ management port
    $composeRaw = Get-Content -LiteralPath $composeSource -Raw
    $publicRabbitCompose = Join-Path $r 'compose.public-rabbit.yaml'
    $composeRaw -replace 'hostname: tasktracker-rabbit', "hostname: tasktracker-rabbit`n    ports: [`"15672:15672`"]" |
        Set-Content -LiteralPath $publicRabbitCompose
    Assert-ValidatorFails 'public-rabbitmq-port' $envFile $publicRabbitCompose

    # 6. Negative: Analytics Worker attached to broker network
    $analyticsBrokerCompose = Join-Path $r 'compose.analytics-broker.yaml'
    $composeRaw -replace '    networks: \[database\]\r?\n    depends_on:\r?\n      api:', "    networks: [database, broker]`n    depends_on:`n      api:" |
        Set-Content -LiteralPath $analyticsBrokerCompose
    Assert-ValidatorFails 'analytics-broker-network' $envFile $analyticsBrokerCompose

    Write-Output 'All positive and negative production configuration validation checks passed.'
}
finally {
    if (Test-Path -LiteralPath $tempRoot.FullName) {
        Remove-Item -LiteralPath $tempRoot.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}
