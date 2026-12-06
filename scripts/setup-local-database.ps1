# PowerShell 7. Configures only this repository's dedicated local Docker database.
# No remote connection string is ever used to execute SQL.
[CmdletBinding()]
param([switch] $RestartApi, [switch] $SeedDemo)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$container = 'maison-calliard-dev-postgres'
$volume = 'maison-calliard-dev-postgres-data'
$database = 'maison_calliard_dev'
$user = 'maison_dev'
$port = 55432
$stateDir = Join-Path $repo '.local'
$statePath = Join-Path $stateDir 'database.json'
$project = Join-Path $repo 'src/MaisonCalliard.Api'
$apiDll = Join-Path $project 'bin/Debug/net9.0/MaisonCalliard.Api.dll'
$userSecretsPath = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Microsoft/UserSecrets/b40ac044-ac41-4b8f-9d24-65159b01f14c/secrets.json'
New-Item -ItemType Directory -Path $stateDir -Force | Out-Null
if (Test-Path -LiteralPath $statePath) {
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    $password = $state.password
} else {
    $password = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
    @{ password=$password } | ConvertTo-Json | Set-Content -LiteralPath $statePath
}
$connection = "Host=127.0.0.1;Port=$port;Database=$database;Username=$user;Password=$password"

function LocalSql([string] $sql) {
    $result = $sql | & docker exec -i --env "PGPASSWORD=$password" $container psql -h 127.0.0.1 -U $user -d $database -v ON_ERROR_STOP=1 -At
    if ($LASTEXITCODE -ne 0) { throw 'Local development SQL command failed.' }
    return ($result -join "`n").Trim()
}

Push-Location $repo
try {
    & git check-ignore --quiet .local/database.json
    if ($LASTEXITCODE -ne 0) { throw '.local must be gitignored before storing local configuration.' }
    $existing = @(& docker ps -a --filter "name=^/$container`$" --format '{{.Names}}')
    if ($LASTEXITCODE -ne 0) { throw 'Docker is unavailable.' }
    if ($existing -contains $container) {
        $label = & docker inspect --format '{{ index .Config.Labels "com.maison-calliard.local-dev" }}' $container
        if ($label -ne 'true') { throw 'Refusing to use a container not owned by this local setup.' }
        & docker start $container | Out-Null
    } else {
        & docker run --detach --pull never --name $container --restart unless-stopped `
            --label com.maison-calliard.local-dev=true --publish "127.0.0.1:${port}:5432" `
            --env "POSTGRES_USER=$user" --env "POSTGRES_DB=$database" --env "POSTGRES_PASSWORD=$password" `
            --mount "type=volume,source=$volume,target=/var/lib/postgresql/data" postgres:16-alpine | Out-Null
    }
    if ($LASTEXITCODE -ne 0) { throw 'Local database container could not be started.' }
    $binding = (& docker port $container 5432/tcp).Trim()
    if ($binding -ne "127.0.0.1:$port") { throw 'Refusing unexpected database port binding.' }
    $ready = $false
    for ($i=0; $i -lt 40; $i++) {
        & docker exec $container pg_isready -h 127.0.0.1 -U $user -d $database *> $null
        if ($LASTEXITCODE -eq 0) { $ready=$true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'Local database did not become ready.' }
    $actualDatabase = LocalSql 'SELECT current_database();'
    if ($actualDatabase -ne $database) { throw 'Unexpected database name; refusing migration.' }
    Write-Output "Verified local target: 127.0.0.1:$port/$actualDatabase (container $container)"
    $hasHistory = LocalSql "SELECT to_regclass('public.`"__EFMigrationsHistory`"') IS NOT NULL;"
    if ($hasHistory -eq 't') { Write-Output 'Migration history before:'; Write-Output (LocalSql 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";') }
    else { Write-Output 'Migration history before: empty local database.' }

    # Generate SQL only. The command-line target is local even if existing secrets
    # still point to Supabase. Applying SQL is exclusively via docker exec above.
    $sqlPath = Join-Path $stateDir 'local-migrations.sql'
    & dotnet ef migrations script 0 20261206124303_EnsureOrderEmailTimestampColumns --idempotent --no-build `
        --project (Join-Path $repo 'src/MaisonCalliard.Infrastructure') --startup-project $project --output $sqlPath `
        -- --environment LocalDatabaseSetup "--ConnectionStrings:DefaultConnection=$connection"
    if ($LASTEXITCODE -ne 0) { throw 'Migration SQL generation failed; build the current API first.' }
    LocalSql (Get-Content -LiteralPath $sqlPath -Raw) | Out-Null
    $schema = LocalSql @'
SELECT (SELECT count(*) FROM information_schema.columns WHERE table_name='Orders'
AND column_name IN ('ReceiptSentAt','CustomerEmailSentAt','InternalNotificationSentAt'))::text
|| ':' || (to_regclass('public."ProductDesigns"') IS NOT NULL)::text;
'@
    if ($schema -ne '3:true') { throw 'Local schema verification failed.' }
    Write-Output 'Schema verified: ProductDesigns exists; all three email timestamp columns exist.'
    Write-Output 'Migration history after:'
    Write-Output (LocalSql 'SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";')

    # Preserve the original secret file locally before changing just DefaultConnection.
    $backupPath = Join-Path $stateDir 'usersecrets-before-local-database.json'
    if ((Test-Path -LiteralPath $userSecretsPath) -and -not (Test-Path -LiteralPath $backupPath)) {
        Copy-Item -LiteralPath $userSecretsPath -Destination $backupPath
    }
    & dotnet user-secrets set 'ConnectionStrings:DefaultConnection' $connection --project $project | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not configure local User Secrets.' }
    $devPath = Join-Path $project 'appsettings.Development.json'
    $dev = if (Test-Path -LiteralPath $devPath) { Get-Content -LiteralPath $devPath -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
    if (-not $dev.ContainsKey('ConnectionStrings')) { $dev.ConnectionStrings=@{} }
    $dev.ConnectionStrings.DefaultConnection = $connection
    $dev | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $devPath
    Write-Output 'Development JSON and User Secrets now both use the verified local database. Other secrets were preserved.'

    if ($SeedDemo) {
        # Clearly named synthetic data only; never copy shared/production data.
        $pixel = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC'
        LocalSql @"
INSERT INTO "Products" ("Id","Name_Se","Name_En","Description_Se","Description_En","Category","ImageUrl","IsAvailable","IsVegan","IsSeason","Ingredients_Se","Ingredients_En","Allergies","PriceOptions","TaxRate")
VALUES ('61111111-1111-4111-8111-111111111111','Triple Chocolate (lokal demo)','Triple Chocolate (local demo)','Endast lokal testdata','Local test data only',0,'$pixel',true,false,false,'Test','Test','[]','[{"Label":"8 bitar","Price":495}]',12)
ON CONFLICT ("Id") DO NOTHING;
INSERT INTO "ProductDesigns" ("Id","ProductId","Name","NameSe","NameEn","ImageUrl","ImagePosition","IsAvailable","SortOrder")
VALUES ('62222222-2222-4222-8222-222222222222','61111111-1111-4111-8111-111111111111','Design 1',NULL,NULL,'$pixel','50% 50%',true,0),
('63333333-3333-4333-8333-333333333333','61111111-1111-4111-8111-111111111111','Design 2',NULL,'Design Two','$pixel','50% 50%',true,1)
ON CONFLICT ("Id") DO NOTHING;
"@ | Out-Null
        Write-Output 'Added clearly marked local demo product with two designs (synthetic data and placeholder images).'
    }

    if ($RestartApi) {
        # Only stop listeners on this repository's API port whose executable belongs here.
        $owners = @(Get-NetTCPConnection -State Listen -LocalPort 5089 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty OwningProcess -Unique)
        foreach ($ownerId in $owners) {
            $process = Get-CimInstance Win32_Process -Filter "ProcessId=$ownerId"
            $isAppHost = $process.ExecutablePath -eq (Join-Path $project 'bin/Debug/net9.0/MaisonCalliard.Api.exe')
            $isThisDotnetApi = $process.Name -eq 'dotnet.exe' -and $process.CommandLine -match [regex]::Escape($apiDll)
            if (-not ($isAppHost -or $isThisDotnetApi)) {
                throw 'Port 5089 belongs to another process; refusing to stop it.'
            }
            Stop-Process -Id $ownerId -Force
        }
        $apiProcess = Start-Process dotnet -ArgumentList @("`"$apiDll`"",'--environment','Development','--contentRoot',"`"$project`"",'--urls','http://localhost:5089',
            "--ConnectionStrings:DefaultConnection=$connection",'--Supabase:Url=','--Resend:Enabled=false') `
            -WorkingDirectory $project -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $stateDir 'api-out.log') -RedirectStandardError (Join-Path $stateDir 'api-error.log')
        $response = $null
        for ($i=0; $i -lt 40; $i++) {
            if ($apiProcess.HasExited) { throw 'Local API exited; inspect .local/api-error.log.' }
            try { $response = Invoke-WebRequest 'http://localhost:5089/api/products' -SkipHttpErrorCheck -TimeoutSec 5; if ($response.StatusCode -eq 200) { break } } catch { }
            Start-Sleep -Seconds 1
        }
        if ($null -eq $response -or $response.StatusCode -ne 200) { throw 'GET /api/products did not return HTTP 200.' }
        $products = @($response.Content | ConvertFrom-Json)
        if ($SeedDemo) {
            $demo = $products | Where-Object id -eq '61111111-1111-4111-8111-111111111111'
            if ($null -eq $demo -or $demo.designs.Count -ne 2 -or -not $demo.designSelectionRequired -or -not $demo.canOrder) {
                throw 'Product response does not contain expected design fields.'
            }
        }
        Write-Output "HTTP 200: http://localhost:5089/api/products; products=$($products.Count); API PID=$($apiProcess.Id)"
        Write-Output 'Local API and persistent database are left running. No remote database was migrated.'
    }
}
finally { Pop-Location }
