#Requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location (Join-Path $PSScriptRoot '..')
if ($env:DOCKER_HOST -or (docker context inspect --format '{{.Endpoints.docker.Host}}') -notmatch '^npipe:' -or
    (docker info --format '{{.OSType}}') -ne 'linux') { throw 'Select local Docker Desktop with Linux containers.' }
$id = [Guid]::NewGuid().ToString('N').Substring(0, 10)
$pg = "tt-c1-pg-$id"
$network = "tt-c1-net-$id"
$root = [IO.Path]::GetFullPath("artifacts/phase-c1-migration/$id", (Get-Location).Path)
New-Item -ItemType Directory -Path $root | Out-Null
$baseline = '20261130213819_AddAnalyticsWorkerRetention'
$latest = '20261204191815_LinkSubTaskAssignmentActivity'
$databases = @('baseline','upgrade','recovery','fresh','negative','intermediate') | ForEach-Object { "tt_c1_${id}_$_" }
$source, $upgraded, $recovery, $fresh, $negative, $intermediate = $databases
$postgresImage = docker image inspect postgres:16 --format '{{.Id}}'
$migrationImage = docker image inspect tasktracker-migrate:latest --format '{{.Id}}'
$times = [ordered]@{}
$started = [DateTime]::UtcNow

function Assert-Instance {
    if ((docker inspect --format '{{index .Config.Labels "tt.c1.run"}}' $pg) -ne $id -or
        (docker network inspect --format '{{.Internal}}' $network) -ne 'true' -or
        (docker inspect --format '{{len .HostConfig.PortBindings}}' $pg) -ne '0') {
        throw 'Rehearsal PostgreSQL identity or isolation check failed.'
    }
}
function Assert-Database([string]$database) {
    Assert-Instance
    if ($database -cnotin $databases -or
        (docker exec $pg psql -XAtqw -U postgres -d $database -c 'SELECT current_database()') -cne $database) {
        throw 'Unexpected target database.'
    }
}
function Invoke-Sql([string]$database, [string]$sql) {
    Assert-Database $database
    $sql | docker exec -i $pg psql -XAtqw -U postgres -d $database -v ON_ERROR_STOP=1
}
function Write-Evidence([string]$name, [scriptblock]$work) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    & $work | Set-Content -LiteralPath (Join-Path $root "$name.txt")
    $times[$name] = [Math]::Round($clock.Elapsed.TotalSeconds, 3)
}
function Invoke-Migration([string]$database, [string]$target, [string]$name, [switch]$ExpectFailure) {
    Assert-Database $database
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $PSNativeCommandUseErrorActionPreference = $false
    $run = @('run','--rm','--network',$network,'--read-only','--cap-drop','ALL','--security-opt','no-new-privileges',
        '--tmpfs','/tmp:rw,exec,nosuid,nodev,size=192m,mode=1777',
        '-e',"ConnectionStrings__PostgreSql=Host=$pg;Port=5432;Database=$database;Username=postgres",$migrationImage,$target)
    docker @run *> (Join-Path $root "$name.txt")
    $result = $LASTEXITCODE
    $times[$name] = [Math]::Round($clock.Elapsed.TotalSeconds, 3)
    if ($ExpectFailure) {
        if (!$result -or !(Select-String -Quiet -SimpleMatch 'Legacy subtask review has no provable current assignee submission' -LiteralPath (Join-Path $root "$name.txt"))) {
            throw "Unexpected negative migration result. See $root."
        }
    } elseif ($result) { throw "Migration failed. See $root/$name.txt." }
}
function Restore-Archive([string]$database) {
    Assert-Database $database
    docker exec $pg pg_restore --exit-on-error --single-transaction --no-owner --no-privileges -U postgres -d $database /tmp/c1-baseline.dump
    'Restore succeeded'
}
function Get-History([string]$database) {
    Invoke-Sql $database 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";'
}
function Get-Schema([string]$database) {
    Assert-Database $database
    docker exec $pg pg_dump --schema-only --no-owner --no-privileges -U postgres -d $database |
        Where-Object { $_ -notmatch '^\\(un)?restrict\s' } |
        ForEach-Object {
            # Restoring a dump can move a text[] cast onto each varchar constant.
            [regex]::Replace($_, "\(\(ARRAY\[('(?:[^']|'')*'::character varying(?:, '(?:[^']|'')*'::character varying)*)\]\)::text\[\]\)",
                { param($match)
                    '(ARRAY[' + ($match.Groups[1].Value -replace "('(?:[^']|'')*'::character varying)", '($1)::text') + '])'
                })
        }
}
function Assert-SameFile([string]$first, [string]$second) {
    if ((Get-FileHash (Join-Path $root "$first.txt")).Hash -ne (Get-FileHash (Join-Path $root "$second.txt")).Hash) {
        throw "Evidence differs between $first and $second."
    }
}

Write-Output "Phase C1 evidence: $root"
docker network create --internal --label "tt.c1.run=$id" $network | Out-Null
docker run -d --name $pg --network $network --label "tt.c1.run=$id" -e POSTGRES_HOST_AUTH_METHOD=trust $postgresImage | Out-Null
Assert-Instance
for ($i = 0; $i -lt 30; $i++) {
    $PSNativeCommandUseErrorActionPreference = $false
    docker exec $pg pg_isready -q -h 127.0.0.1 -U postgres
    $ready = $LASTEXITCODE -eq 0
    $PSNativeCommandUseErrorActionPreference = $true
    if ($ready) { break }
    Start-Sleep -Seconds 1
}
if (!$ready) { throw 'Isolated PostgreSQL did not start.' }
foreach ($database in $databases) {
    Assert-Instance
    docker exec $pg createdb -U postgres $database
}

Invoke-Migration $source $baseline 'prepare-baseline'
Invoke-Sql $source (Get-Content -Raw (Join-Path $PSScriptRoot 'phase-c1/fixture.sql')) | Out-Null
$fingerprint = Get-Content -Raw (Join-Path $PSScriptRoot 'phase-c1/fingerprints.sql')
Write-Evidence 'baseline-history' { Get-History $source }
Write-Evidence 'baseline-schema' { Get-Schema $source }
Write-Evidence 'baseline-data' { Invoke-Sql $source $fingerprint }
Write-Evidence 'backup' {
    Assert-Database $source
    docker exec $pg pg_dump -Fc -U postgres -d $source -f /tmp/c1-baseline.dump
    docker cp "${pg}:/tmp/c1-baseline.dump" (Join-Path $root 'baseline.dump')
    docker exec $pg pg_restore --list /tmp/c1-baseline.dump
}
$archive = Get-Item (Join-Path $root 'baseline.dump')
Write-Evidence 'restore-for-upgrade' { Restore-Archive $upgraded }
Write-Evidence 'restored-data' { Invoke-Sql $upgraded $fingerprint }
Write-Evidence 'restored-schema' { Get-Schema $upgraded }
Assert-SameFile 'baseline-data' 'restored-data'
Assert-SameFile 'baseline-schema' 'restored-schema'

Invoke-Migration $upgraded $latest 'apply-pending'
Write-Evidence 'upgrade-history' { Get-History $upgraded }
$expectedHistory = Get-ChildItem TaskTracker.Core/Migrations -Name |
    Where-Object { $_ -match '^\d{14}_[^.]+\.cs$' } | ForEach-Object { $_ -replace '\.cs$','' } | Sort-Object
if (Compare-Object $expectedHistory (Get-Content (Join-Path $root 'upgrade-history.txt'))) {
    throw 'Applied EF migration history differs from the current checkout.'
}
Write-Evidence 'upgrade-schema' { Get-Schema $upgraded }
Write-Evidence 'upgrade-preservation' { Invoke-Sql $upgraded $fingerprint }
Assert-SameFile 'baseline-data' 'upgrade-preservation'
Write-Evidence 'integrity' { Invoke-Sql $upgraded (Get-Content -Raw (Join-Path $PSScriptRoot 'phase-c1/assertions.sql')) }

Invoke-Migration $fresh $latest 'fresh-install'
Write-Evidence 'fresh-history' { Get-History $fresh }
Write-Evidence 'fresh-schema' { Get-Schema $fresh }
Assert-SameFile 'upgrade-history' 'fresh-history'
Assert-SameFile 'upgrade-schema' 'fresh-schema'
Write-Evidence 'restore-for-recovery' { Restore-Archive $recovery }
Write-Evidence 'recovery-data' { Invoke-Sql $recovery $fingerprint }
Write-Evidence 'recovery-schema' { Get-Schema $recovery }
Write-Evidence 'recovery-history' { Get-History $recovery }
Assert-SameFile 'baseline-data' 'recovery-data'
Assert-SameFile 'baseline-schema' 'recovery-schema'
Assert-SameFile 'baseline-history' 'recovery-history'

Restore-Archive $negative | Out-Null
Invoke-Sql $negative 'UPDATE "SubTasks" SET "Status" = ''InReview'' WHERE "Id" = 103;' | Out-Null
Invoke-Migration $negative $latest 'negative-migration' -ExpectFailure
Write-Evidence 'negative-rollback' {
    Invoke-Sql $negative @'
DO $$
BEGIN
    IF to_regclass('public."SubTaskAssignments"') IS NOT NULL OR
        EXISTS (SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" >= '20261204142449') OR
        EXISTS (SELECT 1 FROM information_schema.columns WHERE table_name = 'SubTaskSubmissions' AND column_name = 'AssignmentId')
    THEN RAISE EXCEPTION 'Failed migration was not atomic'; END IF;
END $$;
SELECT 'Assignment migration left no DDL or history entry';
'@
}
Restore-Archive $intermediate | Out-Null
Invoke-Migration $intermediate '20261204133627_RecordTaskReopeningReason' 'intermediate-before'
Invoke-Sql $intermediate (Get-Content -Raw (Join-Path $PSScriptRoot 'phase-c1/intermediate.sql')) | Out-Null
$outboxFingerprint = @'
SELECT encode(sha256(convert_to(jsonb_agg(to_jsonb(o) ORDER BY "Id")::text, 'UTF8')), 'hex')
FROM "BusinessOutboxMessages" o;
'@
Write-Evidence 'intermediate-outbox-before' { Invoke-Sql $intermediate $outboxFingerprint }
Invoke-Migration $intermediate $latest 'intermediate-after'
Write-Evidence 'intermediate-outbox-after' { Invoke-Sql $intermediate $outboxFingerprint }
Assert-SameFile 'intermediate-outbox-before' 'intermediate-outbox-after'
Write-Evidence 'intermediate-integrity' {
    $observed = Invoke-Sql $intermediate @'
SELECT "TaskActivityId", "Reason" FROM "TaskReopeningDetails" WHERE "TaskActivityId"=901;
SELECT "InvitationId", "DeliveryStatus", "AttemptCount", "DeliveryAttempt", "PublishedAtUtc" IS NOT NULL
FROM "BusinessOutboxMessages" ORDER BY "InvitationId";
'@
    if (($observed -join ',') -cne '901|Rehearsal reopening reason,801|Pending|0|0|f,802|Delivered|1|1|t') {
        throw 'Staged reopening or business outbox records changed unexpectedly.'
    }
    $observed
}
Write-Evidence 'lifecycle' { & (Join-Path $PSScriptRoot 'phase-c1/Test-RestoredLifecycle.ps1') }

[ordered]@{
    run = $id; docker_postgres = $pg; network = $network; databases = $databases
    postgres_image = $postgresImage; migration_image = $migrationImage
    server = (Invoke-Sql $source 'SHOW server_version;')
    pg_dump = (docker exec $pg pg_dump --version); pg_restore = (docker exec $pg pg_restore --version)
    backup_format = 'PostgreSQL custom'; backup_bytes = $archive.Length
    backup_sha256 = (Get-FileHash $archive.FullName).Hash; backup_created_at_utc = $archive.CreationTimeUtc
    started_at_utc = $started; finished_at_utc = [DateTime]::UtcNow; seconds = $times
} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $root 'result.json')
Write-Output "Rehearsal passed. Resources retained under run $id."
