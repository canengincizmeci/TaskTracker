#Requires -Version 7.4
[CmdletBinding()]
param(
    [string]$MigrationImage = '',
    [string]$ProductAnalyticsMigrationImage = ''
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path $PSScriptRoot
Set-Location $repo

function Resolve-ComposeServiceImage {
    param(
        [Parameter(Mandatory = $true)][string]$ServiceName,
        [string]$ExplicitImage = ''
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitImage)) {
        $candidate = $ExplicitImage.Trim()
    }
    else {
        $PSNativeCommandUseErrorActionPreference = $false
        $configLines = docker compose --env-file .env.production.example -f compose.production.yaml --profile migration config --format json 2>&1
        $configExit = $LASTEXITCODE
        $PSNativeCommandUseErrorActionPreference = $true

        $configRaw = ($configLines | Out-String).Trim()
        if ($configExit -ne 0 -or [string]::IsNullOrWhiteSpace($configRaw)) {
            throw "Failed to resolve Docker Compose configuration for service '$ServiceName'. $configRaw"
        }

        $config = $configRaw | ConvertFrom-Json
        $service = $config.services.$ServiceName
        if ($null -eq $service) {
            throw "Service '$ServiceName' was not found in compose.production.yaml (--profile migration)."
        }

        if (-not [string]::IsNullOrWhiteSpace([string]$service.image)) {
            $candidate = ([string]$service.image).Trim()
        }
        else {
            $projectName = ([string]$config.name).Trim()
            if ([string]::IsNullOrWhiteSpace($projectName)) {
                throw "Compose project name could not be determined while resolving image for '$ServiceName'."
            }
            $candidate = "$projectName-$ServiceName"
        }
    }

    $PSNativeCommandUseErrorActionPreference = $false
    $inspectLines = docker image inspect --format '{{.Id}}' $candidate 2>$null
    $inspectExit = $LASTEXITCODE
    $PSNativeCommandUseErrorActionPreference = $true

    $imageId = ($inspectLines | Out-String).Trim()
    if ($inspectExit -ne 0 -or [string]::IsNullOrWhiteSpace($imageId)) {
        throw "Migration image '$candidate' for service '$ServiceName' was not found locally. Build the migration profile first or pass the image explicitly."
    }

    return $candidate
}

function Get-ExpectedMigrationIds {
    param(
        [Parameter(Mandatory = $true)][string]$RelativeDirectory,
        [Parameter(Mandatory = $true)][string]$SnapshotFileName
    )

    $fullDirectory = Join-Path $repo $RelativeDirectory
    $migrations = @(
        Get-ChildItem -LiteralPath $fullDirectory -Filter '*.cs' |
            Where-Object { $_.Name -notlike '*.Designer.cs' -and $_.Name -ne $SnapshotFileName } |
            ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Name) } |
            Sort-Object
    )
    if ($migrations.Count -eq 0) {
        throw "No EF Core migrations were discovered under $RelativeDirectory."
    }

    return $migrations
}

function Assert-MigrationHistory {
    param(
        [Parameter(Mandatory = $true)][string]$ContainerName,
        [Parameter(Mandatory = $true)][string]$Database,
        [Parameter(Mandatory = $true)][string]$Query,
        [Parameter(Mandatory = $true)][string[]]$ExpectedMigrations,
        [Parameter(Mandatory = $true)][string]$Label
    )

    $applied = @(
        docker exec $ContainerName psql -XAtqw -U postgres -d $Database -v ON_ERROR_STOP=1 -c $Query |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
            ForEach-Object { ([string]$_).Trim() }
    )

    $diff = Compare-Object -ReferenceObject $ExpectedMigrations -DifferenceObject $applied -CaseSensitive
    if ($diff -or $applied.Count -ne $ExpectedMigrations.Count) {
        $missing = ($diff | Where-Object SideIndicator -eq '<=' | Select-Object -ExpandProperty InputObject) -join ', '
        $extra = ($diff | Where-Object SideIndicator -eq '=>' | Select-Object -ExpandProperty InputObject) -join ', '
        throw "$Label applied migration history mismatch. Expected=$($ExpectedMigrations.Count), Applied=$($applied.Count), Missing=[$missing], Extra=[$extra]"
    }

    return $applied.Count
}

$MigrationImage = Resolve-ComposeServiceImage -ServiceName 'migrate' -ExplicitImage $MigrationImage
$ProductAnalyticsMigrationImage = Resolve-ComposeServiceImage -ServiceName 'product-analytics-migrate' -ExplicitImage $ProductAnalyticsMigrationImage

$expectedOperationalMigrations = Get-ExpectedMigrationIds -RelativeDirectory 'TaskTracker.Core/Migrations' -SnapshotFileName 'TaskTrackerDbContextModelSnapshot.cs'
$expectedProductAnalyticsMigrations = Get-ExpectedMigrationIds -RelativeDirectory 'TaskTracker.ProductAnalytics.Worker/Migrations' -SnapshotFileName 'ProductAnalyticsDbContextModelSnapshot.cs'

$id = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$network = "tt-ci-mig-net-$id"
$pg = "tt-ci-mig-pg-$id"
$db = "tt_ci_mig_$id"
$paDb = "tt_ci_pa_mig_$id"
$pw = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))

Write-Output "CI migration check $id (operational_image=$MigrationImage, operational_expected=$($expectedOperationalMigrations.Count), db=$db, product_analytics_image=$ProductAnalyticsMigrationImage, product_analytics_expected=$($expectedProductAnalyticsMigrations.Count), pa_db=$paDb)"

try {
    docker network create --internal $network | Out-Null
    docker run -d --name $pg --network $network `
        -e POSTGRES_DB=$db `
        -e POSTGRES_USER=postgres `
        -e POSTGRES_PASSWORD=$pw `
        postgres:16 | Out-Null

    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        $PSNativeCommandUseErrorActionPreference = $false
        docker exec $pg pg_isready -q -h 127.0.0.1 -U postgres -d $db 2>$null
        $ready = ($LASTEXITCODE -eq 0)
        $PSNativeCommandUseErrorActionPreference = $true
        if ($ready) { break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) {
        throw 'Isolated CI migration PostgreSQL container did not become ready.'
    }

    $operationalConnectionString = "Host=$pg;Port=5432;Database=$db;Username=postgres;Password=$pw"
    $operationalQuery = 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";'

    docker run --rm --network $network `
        --read-only --cap-drop ALL --security-opt no-new-privileges `
        --tmpfs /tmp:rw,noexec,nosuid,nodev,size=64m,mode=1777 `
        --tmpfs /run/tasktracker-bundle:rw,exec,nosuid,nodev,size=192m,mode=0700,uid=1654,gid=1654 `
        -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/run/tasktracker-bundle `
        -e "ConnectionStrings__PostgreSql=$operationalConnectionString" `
        $MigrationImage

    $operationalAppliedCount = Assert-MigrationHistory -ContainerName $pg -Database $db -Query $operationalQuery -ExpectedMigrations $expectedOperationalMigrations -Label 'Operational (pass 1)'

    docker run --rm --network $network `
        --read-only --cap-drop ALL --security-opt no-new-privileges `
        --tmpfs /tmp:rw,noexec,nosuid,nodev,size=64m,mode=1777 `
        --tmpfs /run/tasktracker-bundle:rw,exec,nosuid,nodev,size=192m,mode=0700,uid=1654,gid=1654 `
        -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/run/tasktracker-bundle `
        -e "ConnectionStrings__PostgreSql=$operationalConnectionString" `
        $MigrationImage

    $operationalIdempotentCount = Assert-MigrationHistory -ContainerName $pg -Database $db -Query $operationalQuery -ExpectedMigrations $expectedOperationalMigrations -Label 'Operational (pass 2 idempotency)'

    docker exec $pg psql -XAtqw -U postgres -d postgres -v ON_ERROR_STOP=1 -c "CREATE DATABASE $paDb;" | Out-Null

    $productAnalyticsConnectionString = "Host=$pg;Port=5432;Database=$paDb;Username=postgres;Password=$pw"
    $productAnalyticsQuery = 'SELECT "MigrationId" FROM product_analytics."__EFMigrationsHistory" ORDER BY "MigrationId";'

    docker run --rm --network $network `
        --read-only --cap-drop ALL --security-opt no-new-privileges `
        --tmpfs /tmp:rw,noexec,nosuid,nodev,size=64m,mode=1777 `
        -e ASPNETCORE_ENVIRONMENT=Production `
        -e "ConnectionStrings__ProductAnalyticsPostgreSql=$productAnalyticsConnectionString" `
        $ProductAnalyticsMigrationImage --migrate

    $productAnalyticsAppliedCount = Assert-MigrationHistory -ContainerName $pg -Database $paDb -Query $productAnalyticsQuery -ExpectedMigrations $expectedProductAnalyticsMigrations -Label 'Product Analytics (pass 1)'

    docker run --rm --network $network `
        --read-only --cap-drop ALL --security-opt no-new-privileges `
        --tmpfs /tmp:rw,noexec,nosuid,nodev,size=64m,mode=1777 `
        -e ASPNETCORE_ENVIRONMENT=Production `
        -e "ConnectionStrings__ProductAnalyticsPostgreSql=$productAnalyticsConnectionString" `
        $ProductAnalyticsMigrationImage --migrate

    $productAnalyticsIdempotentCount = Assert-MigrationHistory -ContainerName $pg -Database $paDb -Query $productAnalyticsQuery -ExpectedMigrations $expectedProductAnalyticsMigrations -Label 'Product Analytics (pass 2 idempotency)'

    Write-Output "CI migration check passed: operational=$operationalAppliedCount/$operationalIdempotentCount (idempotent) on $db; product_analytics=$productAnalyticsAppliedCount/$productAnalyticsIdempotentCount (idempotent) on $paDb."
}
finally {
    $PSNativeCommandUseErrorActionPreference = $false
    docker rm -f $pg 2>$null | Out-Null
    docker network rm $network 2>$null | Out-Null
    $PSNativeCommandUseErrorActionPreference = $true
}
