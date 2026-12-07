#Requires -Version 7.4
[CmdletBinding()]
param([switch]$ResumeWorker)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'LocalMessagingTools.ps1')
$project = 'tasktracker-messaging-dev'
$directory = Join-Path $root 'artifacts/messaging-dev'
$envFile = Join-Path $directory '.env'
$composeFile = Join-Path $PSScriptRoot 'compose.messaging-dev.yaml'
$settings = [ordered]@{
    TT_DEV_POSTGRES_PASSWORD = 32
    TT_DEV_RABBIT_ADMIN_PASSWORD = 32
    TT_DEV_RABBIT_APP_PASSWORD = 32
    TT_DEV_JWT_KEY = 64
    TT_DEV_HMAC_KEY = 32
}

if ($env:DOCKER_HOST -or (Require-Tool docker @('context','inspect','--format','{{.Endpoints.docker.Host}}') 'Docker context unavailable.') -notmatch '^npipe:') {
    throw 'Select a local Docker Desktop context before starting the messaging sandbox.'
}
if ((Require-Tool docker @('info','--format','{{.OSType}}') 'Start Docker Desktop before starting the sandbox.') -ne 'linux') {
    throw 'The messaging sandbox requires Docker Desktop in Linux container mode.'
}
foreach ($key in $settings.Keys) {
    if (Test-Path "Env:$key") {
        throw "Unset $key in this shell so Compose uses the sandbox env file."
    }
}

[void][IO.Directory]::CreateDirectory($directory)
$compose = @('compose', '--project-name', $project, '--env-file', $envFile, '-f', $composeFile)
if ($ResumeWorker -and !(Test-Path -LiteralPath $envFile)) {
    throw 'Start the sandbox before using -ResumeWorker.'
}
if (!(Test-Path -LiteralPath $envFile)) {
    $lines = foreach ($key in $settings.Keys) {
        $secret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes($settings[$key]))
        "$key=$secret"
    }
    New-Item -ItemType File -Path $envFile -Value ($lines -join "`n") | Out-Null
}

if (!$ResumeWorker) {
    $certificate = Join-Path $root 'artifacts/mailpit-tls/cert.pem'
    $privateKey = Join-Path $root 'artifacts/mailpit-tls/key.pem'
    if (!(Test-Path -LiteralPath $certificate) -and !(Test-Path -LiteralPath $privateKey)) {
        & (Join-Path $PSScriptRoot 'New-MailpitCertificate.ps1')
    }
    $mailpitCertificate = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPemFile($certificate, $privateKey)
    try {
        if ($mailpitCertificate.NotAfter -le (Get-Date)) {
            throw 'The Mailpit certificate expired. Move the expired certificate and key before rotating.'
        }
    }
    finally {
        $mailpitCertificate.Dispose()
    }

    $build = Invoke-Tool dotnet @('build',(Join-Path $root 'TaskTracker.slnx'),'--configuration','Debug') 180
    ($build.Output + $build.ErrorText) | Set-Content (Join-Path $directory 'build.log')
    if ($build.Code -ne 0) { throw 'Sandbox build failed. See artifacts/messaging-dev/build.log.' }
    Require-Tool docker ($compose + @('config','--quiet')) 'Sandbox Compose configuration is invalid.' | Out-Null
    Require-Tool docker ($compose + @('up','-d','--wait','--wait-timeout','90','postgres','rabbitmq','mailpit')) 'Check sandbox PostgreSQL, RabbitMQ and Mailpit container health.' 105 | Out-Null

    # Provision a non-admin app identity on the sandbox broker with access only to its messaging resources.
    $provision = @'
set -eu
if ! rabbitmqctl -q list_users | cut -f1 | grep -Fxq dev_worker; then
    rabbitmqctl add_user dev_worker "$TT_DEV_RABBIT_APP_PASSWORD"
fi
rabbitmqctl authenticate_user dev_worker "$TT_DEV_RABBIT_APP_PASSWORD"
rabbitmqctl set_permissions -p tasktracker_dev dev_worker \
    '^tasktracker\.(events|email\.(dead|invitation\.(v1|dlq)))$' \
    '^tasktracker\.(events|email\.(dead|invitation\.(v1|dlq)))$' \
    '^tasktracker\.(events|email\.(dead|invitation\.v1))$'
'@
    Require-Tool docker ($compose + @('exec','-T','rabbitmq','sh','-ec',($provision -replace '\r',''))) 'Could not provision the sandbox RabbitMQ account.' 35 | Out-Null
    $migration = Invoke-Tool docker ($compose + @('up','--build','--no-deps','--exit-code-from','migrate','migrate')) 420
    ($migration.Output + $migration.ErrorText) | Set-Content (Join-Path $directory 'migration.log')
    if ($migration.Code -ne 0) { throw 'Sandbox migration failed. See artifacts/messaging-dev/migration.log.' }
    Require-Tool docker ($compose + @('up','-d','--no-deps','--force-recreate','api','worker')) 'Could not start the sandbox API and Worker.' 65 | Out-Null
}
else {
    Require-Tool docker ($compose + @('start','worker')) 'Could not resume the sandbox Worker. Check its Compose state.' 30 | Out-Null
}

$deadline = [Diagnostics.Stopwatch]::StartNew()
do {
    try {
        Invoke-WebRequest 'http://127.0.0.1:15880/health' -ConnectionTimeoutSeconds 2 -OperationTimeoutSeconds 2 -NoProxy | Out-Null
        $queues = Require-Tool docker ($compose + @('exec','-T','rabbitmq','rabbitmqctl','-q','list_queues','-p','tasktracker_dev','name','consumers','--timeout','5')) 'Sandbox RabbitMQ queue probe failed.'
        $queues = $queues -split '\r?\n'
        if ($queues -match '^tasktracker\.email\.invitation\.v1\s+1$') {
            Write-Output 'Messaging sandbox ready. API http://127.0.0.1:15880 | Mailpit http://127.0.0.1:15825'
            return
        }
    }
    catch { Write-Verbose $_.Exception.Message }
    Start-Sleep -Milliseconds 500
} while ($deadline.Elapsed.TotalSeconds -lt 35)
throw 'The sandbox API or invitation consumer did not become ready. Inspect Compose logs for api, worker and rabbitmq.'
