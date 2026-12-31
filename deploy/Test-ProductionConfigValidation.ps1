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
    [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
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
    $paDbAdminPw = New-Secret
    $rabbitAdminPw = New-Secret
    $rabbitWorkerPw = New-Secret
    $rabbitPaWorkerPw = New-Secret

    $dbPwFile = Join-Path $r 'postgres-bootstrap-password'
    Set-Content -LiteralPath $dbPwFile -Value $dbAdminPw -NoNewline

    $paDbPwFile = Join-Path $r 'product-analytics-postgres-bootstrap-password'
    Set-Content -LiteralPath $paDbPwFile -Value $paDbAdminPw -NoNewline

    $trustDir = New-Item -ItemType Directory -Path (Join-Path $r 'proxy-trust')
    $mlArtifactsDir = New-Item -ItemType Directory -Path (Join-Path $r 'ml-artifacts')

    $apiDir = Write-SecretDir $r 'api-secrets' @{
        ConnectionStrings__PostgreSql                 = "Host=db;Database=tasktracker;Username=tasktracker_api;Password=$(New-Secret)"
        ConnectionStrings__ProductAnalyticsPostgreSql = "Host=product-analytics-db;Database=tasktracker_product_analytics;Username=tt_product_analytics_reader;Password=$(New-Secret)"
        TokenOptions__SecurityKey                     = New-Secret
        PasswordRecovery__HmacSecret                  = New-Secret
        ProductAnalytics__PseudonymizationSecret      = New-Secret
        Smtp__User                                    = 'synthetic-api-user'
        Smtp__Pass                                    = New-Secret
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
    $paMigDir = Write-SecretDir $r 'product-analytics-migration-secrets' @{
        ConnectionStrings__ProductAnalyticsPostgreSql = "Host=product-analytics-db;Database=tasktracker_product_analytics;Username=tt_pa_migrator;Password=$(New-Secret)"
    }
    $paWorkerDir = Write-SecretDir $r 'product-analytics-secrets' @{
        ConnectionStrings__OperationalPostgreSql      = "Host=db;Database=tasktracker;Username=tt_pa_outbox_worker;Password=$(New-Secret)"
        ConnectionStrings__ProductAnalyticsPostgreSql = "Host=product-analytics-db;Database=tasktracker_product_analytics;Username=tt_product_analytics_worker;Password=$(New-Secret)"
        RabbitMq__Password                            = $rabbitPaWorkerPw
    }

    $defs = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'rabbitmq/definitions.example.json') -Raw | ConvertFrom-Json
    $defs.users[0].password_hash = Get-RabbitHash $rabbitAdminPw
    $defs.users[1].password_hash = Get-RabbitHash $rabbitWorkerPw
    $defs.users[2].password_hash = Get-RabbitHash $rabbitPaWorkerPw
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
PRODUCT_ANALYTICS_DB=tasktracker_product_analytics
PRODUCT_ANALYTICS_ADMIN_USER=postgres
TASKTRACKER_PRODUCT_ANALYTICS_DB_ADMIN_PASSWORD_FILE=$($paDbPwFile.Replace('\','/'))
TASKTRACKER_PRODUCT_ANALYTICS_MIGRATION_SECRETS_DIR=$paMigDir
TASKTRACKER_PRODUCT_ANALYTICS_SECRETS_DIR=$paWorkerDir
TASKTRACKER_PRODUCT_ANALYTICS_RAW_RETENTION_DAYS=0
TASKTRACKER_ML_ENABLED=false
TASKTRACKER_ML_TIMEOUT_SECONDS=5
TASKTRACKER_ML_ARTIFACTS_DIR=$($mlArtifactsDir.FullName.Replace('\','/'))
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

    # 6b. Negative: Publicly exposed ML service port
    $publicMlCompose = Join-Path $r 'compose.public-ml.yaml'
    $composeRaw -replace '    networks: \[ml_inference\]', "    networks: [ml_inference]`n    ports: [`"8001:8001`"]" |
        Set-Content -LiteralPath $publicMlCompose
    Assert-ValidatorFails 'public-ml-port' $envFile $publicMlCompose

    # 6c. Negative: ML service attached to database network
    $mlDbCompose = Join-Path $r 'compose.ml-database.yaml'
    $composeRaw -replace '    networks: \[ml_inference\]', "    networks: [ml_inference, database]" |
        Set-Content -LiteralPath $mlDbCompose
    Assert-ValidatorFails 'ml-database-network' $envFile $mlDbCompose

    # 7. Negative: Missing Product Analytics worker credential (RabbitMq__Password)
    $paSecretFile = Join-Path $paWorkerDir 'RabbitMq__Password'
    $savedPaSecret = Get-Content -LiteralPath $paSecretFile -Raw
    Remove-Item -LiteralPath $paSecretFile
    try {
        Assert-ValidatorFails 'missing-pa-worker-credential' $envFile
    } finally {
        Set-Content -LiteralPath $paSecretFile -Value $savedPaSecret -NoNewline
    }

    # 8. Negative: Product Analytics RabbitMQ hash mismatch
    $badPaDefs = $savedDefs | ConvertFrom-Json
    $badPaDefs.users[2].password_hash = Get-RabbitHash (New-Secret)
    $badPaDefs | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $defsFile
    try {
        Assert-ValidatorFails 'pa-rabbitmq-hash-mismatch' $envFile
    } finally {
        Set-Content -LiteralPath $defsFile -Value $savedDefs -NoNewline
    }

    # 9. Negative: Short TokenOptions__SecurityKey (< 64 chars)
    $tokenKeyFile = Join-Path $apiDir 'TokenOptions__SecurityKey'
    $savedTokenKey = Get-Content -LiteralPath $tokenKeyFile -Raw
    Set-Content -LiteralPath $tokenKeyFile -Value 'short-key-under-64-chars-fails-hmacsha512' -NoNewline
    try {
        Assert-ValidatorFails 'short-token-security-key' $envFile
    } finally {
        Set-Content -LiteralPath $tokenKeyFile -Value $savedTokenKey -NoNewline
    }

    Write-Output 'All positive and negative production configuration validation checks passed.'
}
finally {
    if (Test-Path -LiteralPath $tempRoot.FullName) {
        Remove-Item -LiteralPath $tempRoot.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}
