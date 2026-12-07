#Requires -Version 7.4
[CmdletBinding()]
param([string]$MigrationImage = '')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path $PSScriptRoot
Set-Location $repo

if ([string]::IsNullOrWhiteSpace($MigrationImage)) {
    $MigrationImage = (docker compose --env-file .env.production.example -f compose.production.yaml --profile migration images -q migrate | Select-Object -First 1).Trim()
    if ([string]::IsNullOrWhiteSpace($MigrationImage)) {
        throw 'Migration image not found. Build the migrate profile first or pass -MigrationImage.'
    }
}

$expectedMigrations = @(
    Get-ChildItem -LiteralPath (Join-Path $repo 'TaskTracker.Core/Migrations') -Filter '*.cs' |
        Where-Object { $_.Name -notlike '*.Designer.cs' -and $_.Name -ne 'TaskTrackerDbContextModelSnapshot.cs' } |
        ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_.Name) } |
        Sort-Object
)
if ($expectedMigrations.Count -eq 0) {
    throw 'No EF Core migrations were discovered under TaskTracker.Core/Migrations.'
}

$id = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$network = "tt-ci-mig-net-$id"
$pg = "tt-ci-mig-pg-$id"
$db = "tt_ci_mig_$id"
$pw = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))

Write-Output "CI migration check $id (image=$MigrationImage, expected_count=$($expectedMigrations.Count), db=$db)"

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

    docker run --rm --network $network `
        --read-only --cap-drop ALL --security-opt no-new-privileges `
        --tmpfs /tmp:rw,noexec,nosuid,nodev,size=64m,mode=1777 `
        --tmpfs /run/tasktracker-bundle:rw,exec,nosuid,nodev,size=192m,mode=0700,uid=1654,gid=1654 `
        -e DOTNET_BUNDLE_EXTRACT_BASE_DIR=/run/tasktracker-bundle `
        -e "ConnectionStrings__PostgreSql=Host=$pg;Port=5432;Database=$db;Username=postgres;Password=$pw" `
        $MigrationImage

    $applied = @(
        docker exec $pg psql -XAtqw -U postgres -d $db -v ON_ERROR_STOP=1 `
            -c 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";' |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
            ForEach-Object { $_.Trim() }
    )

    $diff = Compare-Object -ReferenceObject $expectedMigrations -DifferenceObject $applied -CaseSensitive
    if ($diff -or $applied.Count -ne $expectedMigrations.Count) {
        $missing = ($diff | Where-Object SideIndicator -eq '<=' | Select-Object -ExpandProperty InputObject) -join ', '
        $extra = ($diff | Where-Object SideIndicator -eq '=>' | Select-Object -ExpandProperty InputObject) -join ', '
        throw "Applied migration history mismatch. Expected=$($expectedMigrations.Count), Applied=$($applied.Count), Missing=[$missing], Extra=[$extra]"
    }

    Write-Output "CI migration check passed: $($applied.Count) migrations applied and verified against $db."
}
finally {
    $PSNativeCommandUseErrorActionPreference = $false
    docker rm -f $pg 2>$null | Out-Null
    docker network rm $network 2>$null | Out-Null
    $PSNativeCommandUseErrorActionPreference = $true
}
