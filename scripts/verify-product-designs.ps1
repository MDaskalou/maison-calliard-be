# Requires PowerShell 7, Docker with postgres:16-alpine already available, dotnet-ef,
# and a current Debug build. Uses only a new disposable local database/container.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$runId = [Guid]::NewGuid().ToString('N')
$container = "mc-design-check-$runId"
$scratch = Join-Path ([IO.Path]::GetTempPath()) $container
$baseline = '20261202120000_AddStripeCardPaymentVerifiedAt'
$migration = '20261206114035_AddProductDesigns'
$passed = [Collections.Generic.List[string]]::new()
$api = $null
$started = $false
New-Item -ItemType Directory -Path (Join-Path $scratch 'wwwroot/uploads') -Force | Out-Null

function Check([bool] $condition, [string] $description) {
    if (-not $condition) { throw "FAILED: $description" }
    $passed.Add($description)
    Write-Output "PASS: $description"
}
function Sql([string] $sql, [string] $database = 'design_check') {
    $result = $sql | & docker exec -i --env PGPASSWORD=design-test-only $container psql -h 127.0.0.1 -U postgres -d $database -v ON_ERROR_STOP=1 -At
    if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL command failed.' }
    return ($result -join "`n").Trim()
}
function GenerateSql([string] $from, [string] $to, [string] $file) {
    & dotnet ef migrations script $from $to --idempotent --no-build `
        --project (Join-Path $repo 'src/MaisonCalliard.Infrastructure') `
        --startup-project (Join-Path $repo 'src/MaisonCalliard.Api') --output $file `
        -- --environment DesignVerification --contentRoot $scratch `
        '--ConnectionStrings:DefaultConnection=Host=127.0.0.1;Database=design_check;Username=postgres;Password=design-test-only'
    if ($LASTEXITCODE -ne 0) { throw 'Migration SQL generation failed.' }
}
function Base64Url([byte[]] $bytes) { [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_') }
function Request([string] $method, [string] $path, $body = $null, [int] $expected = 200,
    [bool] $admin = $true, $form = $null) {
    $parameters = @{ Uri = "$baseUrl$path"; Method = $method; SkipHttpErrorCheck = $true; TimeoutSec = 20 }
    if ($admin) { $parameters.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $form) { $parameters.Form = $form }
    elseif ($null -ne $body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = $body | ConvertTo-Json -Depth 15 -Compress
    }
    $response = Invoke-WebRequest @parameters
    $content = if ($response.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($response.Content) } else { $response.Content }
    if ([int]$response.StatusCode -ne $expected) {
        throw "HTTP $method $path expected $expected, got $($response.StatusCode): $content"
    }
    if ($content) { return ($content | ConvertFrom-Json) }
}
function OrderBody($items) {
    return @{ items = @($items); pickupDateTime = '2027-01-15T12:00:00Z'; location = 'Verification';
        customerName = 'Local Test'; email = 'test@example.invalid'; phone = '0700000000' }
}
function Line([string] $cartId, $designId = $null, [string] $productId = $product.id) {
    $line = @{ cartId = $cartId; productId = $productId; optionLabel = '8 bitar'; quantity = 1 }
    if ($null -ne $designId) { $line.designId = $designId }
    return $line
}
function DesignForm([string] $name, [bool] $available = $true, [bool] $withImage = $true) {
    $form = @{ name = $name; isAvailable = $available.ToString(); sortOrder = '0'; imagePosition = '50% 50%' }
    if ($withImage) { $form.image = Get-Item -LiteralPath $imagePath }
    return $form
}

Push-Location $repo
try {
    $baselineSql = Join-Path $scratch 'baseline.sql'
    $designSql = Join-Path $scratch 'designs.sql'
    $repairSql = Join-Path $scratch 'email-repair.sql'
    GenerateSql '0' $baseline $baselineSql
    GenerateSql $baseline $migration $designSql
    GenerateSql $migration '20261206124303_EnsureOrderEmailTimestampColumns' $repairSql
    $run = & docker run --detach --rm --pull never --name $container --memory 512m --cpus 1 `
        --publish '127.0.0.1::5432' --env POSTGRES_PASSWORD=design-test-only --env POSTGRES_DB=design_check postgres:16-alpine
    if ($LASTEXITCODE -ne 0) { throw 'Could not create isolated PostgreSQL container.' }
    $started = $true
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        & docker exec $container pg_isready -h 127.0.0.1 -U postgres -d design_check *> $null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw 'PostgreSQL did not become ready.' }
    $binding = (& docker port $container 5432/tcp).Trim()
    if ($binding -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Database must be bound to loopback only.' }
    $databasePort = $Matches[1]
    Sql (Get-Content -LiteralPath $baselineSql -Raw) | Out-Null
    $missing = Sql @'
SELECT count(*) FROM information_schema.columns WHERE table_name='Orders'
AND column_name IN ('ReceiptSentAt','CustomerEmailSentAt','InternalNotificationSentAt');
'@
    Check ($missing -eq '0') 'Confirmed historical EF baseline is missing the three email timestamp columns'
    # Explicit fixture repair only, equivalent to the two unregistered legacy migrations.
    # Do not silently add these columns to the design migration or alter old migration history.
    Sql @'
ALTER TABLE "Orders" ADD COLUMN "ReceiptSentAt" timestamp with time zone NULL;
ALTER TABLE "Orders" ADD COLUMN "CustomerEmailSentAt" timestamp with time zone NULL;
ALTER TABLE "Orders" ADD COLUMN "InternalNotificationSentAt" timestamp with time zone NULL;
INSERT INTO "Products" ("Id","Name_Se","Name_En","Description_Se","Description_En","Category","ImageUrl","IsAvailable","IsVegan","IsSeason","Ingredients_Se","Ingredients_En","Allergies","PriceOptions","TaxRate")
VALUES ('11111111-1111-4111-8111-111111111111','Legacy cake','Legacy cake','','',0,'',true,false,false,'','','[]','[{"Label":"8 bitar","Price":400}]',12);
INSERT INTO "Orders" ("Id","Total","TaxAmount","PickupDateTime","Location","CustomerName","Email","Phone","Status","IsPrinted","CreatedAt","PaidAt")
VALUES ('44444444-4444-4444-8444-444444444444',400,42.86,'2027-01-15T12:00:00Z','Verification','Legacy customer','legacy@example.invalid','0700000000',2,true,now(),now());
INSERT INTO "CartItems" ("Id","OrderId","CartId","ProductId","Name","OptionLabel","Price","Quantity","TaxRate")
VALUES ('55555555-5555-4555-8555-555555555555','44444444-4444-4444-8444-444444444444','legacy-line','11111111-1111-4111-8111-111111111111','Historical cake','8 bitar',400,1,12);
'@ | Out-Null
    Sql (Get-Content -LiteralPath $designSql -Raw) | Out-Null
    Check ((Sql 'SELECT count(*) FROM "CartItems" WHERE "DesignId" IS NULL AND "Name"=''Historical cake'' AND "Price"=400;') -eq '1') 'Design migration preserves legacy order data with null design'
    Sql (Get-Content -LiteralPath $designSql -Raw) | Out-Null
    Check ((Sql "SELECT count(*) FROM `"__EFMigrationsHistory`" WHERE `"MigrationId`"='$migration';") -eq '1') 'Idempotent design SQL can be reapplied without duplicate migration history'
    Sql 'CREATE DATABASE design_empty;' 'postgres' | Out-Null
    Sql (Get-Content -LiteralPath $baselineSql -Raw) 'design_empty' | Out-Null
    Sql (Get-Content -LiteralPath $designSql -Raw) 'design_empty' | Out-Null
    Check ((Sql 'SELECT count(*) FROM "ProductDesigns";' 'design_empty') -eq '0') 'New design migration also applies on an empty historical database'

    # Verify the registered email repair on missing, partially existing and
    # already existing columns without touching any shared database.
    Sql 'ALTER TABLE "Orders" ADD COLUMN "ReceiptSentAt" timestamp with time zone NULL;' 'design_empty' | Out-Null
    Sql (Get-Content -LiteralPath $repairSql -Raw) 'design_empty' | Out-Null
    Check ((Sql "SELECT count(*) FROM information_schema.columns WHERE table_name='Orders' AND column_name IN ('ReceiptSentAt','CustomerEmailSentAt','InternalNotificationSentAt');" 'design_empty') -eq '3') 'Email repair completes a partially existing schema'
    Sql 'CREATE DATABASE design_fresh;' 'postgres' | Out-Null
    Sql (Get-Content -LiteralPath $baselineSql -Raw) 'design_fresh' | Out-Null
    Sql (Get-Content -LiteralPath $designSql -Raw) 'design_fresh' | Out-Null
    Sql (Get-Content -LiteralPath $repairSql -Raw) 'design_fresh' | Out-Null
    Check ((Sql "SELECT count(*) FROM information_schema.columns WHERE table_name='Orders' AND column_name IN ('ReceiptSentAt','CustomerEmailSentAt','InternalNotificationSentAt');" 'design_fresh') -eq '3') 'Full migration chain now creates all email columns on a fresh database'
    Sql @'
UPDATE "Orders" SET "ReceiptSentAt"='2026-01-02T03:04:05Z', "InternalNotificationSentAt"='2026-01-03T03:04:05Z';
'@ | Out-Null
    Sql (Get-Content -LiteralPath $repairSql -Raw) | Out-Null
    Check ((Sql 'SELECT count(*) FROM "Orders" WHERE "CustomerEmailSentAt"="ReceiptSentAt" AND "InternalNotificationSentAt"=''2026-01-03T03:04:05Z'';') -eq '1') 'Email repair backfills accepted customer sends without changing internal send history'
    Sql (Get-Content -LiteralPath $repairSql -Raw) | Out-Null

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start(); $apiPort = $listener.LocalEndpoint.Port; $listener.Stop()
    $baseUrl = "http://127.0.0.1:$apiPort"
    $jwtKey = 'local-design-verification-key-for-tests-only-2026'
    $header = Base64Url ([Text.Encoding]::UTF8.GetBytes('{"alg":"HS256","typ":"JWT"}'))
    $payload = Base64Url ([Text.Encoding]::UTF8.GetBytes((@{ iss='DesignVerification'; aud='DesignVerification';
        exp=[DateTimeOffset]::UtcNow.AddHours(1).ToUnixTimeSeconds();
        'http://schemas.microsoft.com/ws/2008/06/identity/claims/role'='admin' } | ConvertTo-Json -Compress)))
    $hmac = [Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($jwtKey))
    $token = "$header.$payload.$(Base64Url ($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes("$header.$payload"))))"
    $hmac.Dispose()
    $config = @{
        ConnectionStrings = @{ DefaultConnection = "Host=127.0.0.1;Port=$databasePort;Database=design_check;Username=postgres;Password=design-test-only" }
        Jwt = @{ Key=$jwtKey; Issuer='DesignVerification'; Audience='DesignVerification' }
        Logto = @{ Endpoint='' }; Supabase = @{ Url=''; ServiceRoleKey='' }
        Stripe = @{ SecretKey=''; WebhookSecret='' }; Resend = @{ Enabled=$false; ApiKey='' }
        App = @{ BaseUrl=$baseUrl }; Logging = @{ LogLevel = @{ Default='Warning' } }
    }
    $config | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $scratch 'appsettings.json')
    $dll = Join-Path $repo 'src/MaisonCalliard.Api/bin/Debug/net9.0/MaisonCalliard.Api.dll'
    $api = Start-Process dotnet -ArgumentList @("`"$dll`"",'--environment','DesignVerification','--contentRoot',"`"$scratch`"",'--urls',$baseUrl,
        "--ConnectionStrings:DefaultConnection=$($config.ConnectionStrings.DefaultConnection)",
        "--Jwt:Key=$jwtKey",'--Jwt:Issuer=DesignVerification','--Jwt:Audience=DesignVerification',"--App:BaseUrl=$baseUrl",
        '--Logto:Endpoint=','--Supabase:Url=','--Stripe:SecretKey=','--Stripe:WebhookSecret=','--Resend:Enabled=false','--Resend:ApiKey=') `
        -WorkingDirectory $scratch -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $scratch 'api-out.log') -RedirectStandardError (Join-Path $scratch 'api-error.log')
    $ready = $false
    for ($i = 0; $i -lt 40; $i++) {
        if ($api.HasExited) { throw "Isolated API exited; see $scratch/api-error.log" }
        try { $null = Request GET '/api/products' $null 200 $false; $ready = $true; break } catch { Start-Sleep -Seconds 1 }
    }
    if (-not $ready) { throw "Isolated API did not become ready; see $scratch/api-out.log" }
    $legacy = Request GET '/api/orders/44444444-4444-4444-8444-444444444444'
    Check ($legacy.items[0].name -eq 'Historical cake' -and $null -eq $legacy.items[0].designId) 'API reads legacy order without design'
    $legacyNew = Request POST '/api/orders' (OrderBody @((Line 'legacy-new' $null '11111111-1111-4111-8111-111111111111'))) 201 $false
    Check ($legacyNew.total -eq 400 -and $null -eq $legacyNew.items[0].designId) 'Legacy product remains orderable without design'

    $productForm = @{ nameSe='Triple Chocolate'; nameEn='Triple Chocolate'; category='cake'; ingredientsSe='Test'; ingredientsEn='Test';
        isAvailable='true'; taxRate='12'; 'priceOptions[0].label'='8 bitar'; 'priceOptions[0].price'='495' }
    $product = Request POST '/api/products' $null 201 $true $productForm
    $imagePath = Join-Path $scratch 'design.png'
    [IO.File]::WriteAllBytes($imagePath, [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC'))
    $null = Request GET "/api/products/$($product.id)/designs" $null 401 $false
    $null = Request POST "/api/products/$($product.id)/designs" $null 400 $true (DesignForm 'Missing image' $true $false)
    $first = Request POST "/api/products/$($product.id)/designs" $null 201 $true (DesignForm 'Design 1')
    $single = Request POST '/api/orders' (OrderBody @((Line 'single'))) 201 $false
    Check ($single.items[0].designId -eq $first.id -and $single.items[0].designName -eq 'Design 1') 'One available design is automatically selected and persisted'
    $second = Request POST "/api/products/$($product.id)/designs" $null 201 $true (DesignForm 'Design 2')
    $null = Request POST '/api/orders' (OrderBody @((Line 'missing'))) 400 $false
    $null = Request POST '/api/orders' (OrderBody @((Line 'unknown' ([Guid]::NewGuid().ToString())))) 400 $false
    $null = Request POST '/api/orders' (OrderBody @((Line 'foreign' $first.id '11111111-1111-4111-8111-111111111111'))) 400 $false
    $null = Request POST '/api/orders' (OrderBody @((Line 'same' $first.id),(Line ' same ' $second.id))) 400 $false
    Check $true 'HTTP validation rejects missing, unknown, foreign design and duplicate cartId'
    $a = Line 'a' $first.id; $a.price = 1; $a.designName = 'Forged'
    $order = Request POST '/api/orders' (OrderBody @($a,(Line 'b' $second.id))) 201 $false
    $loaded = Request GET "/api/orders/$($order.id)"
    Check ($loaded.items.Count -eq 2 -and $loaded.total -eq 990 -and $loaded.items[0].price -eq 495 `
        -and ((@($loaded.items.designName | Sort-Object) -join ',') -eq 'Design 1,Design 2')) 'Two designs of the same product and size survive PostgreSQL reload at server price'
    $oldImage = ($loaded.items | Where-Object cartId -eq 'a').designImageUrl
    $edit = DesignForm 'Renamed design'; $edit.nameEn = 'Optional translation'
    $renamed = Request PUT "/api/products/$($product.id)/designs/$($first.id)" $null 200 $true $edit
    Check ($renamed.id -eq $first.id -and $renamed.imageUrl -ne $oldImage) 'Design edit preserves stable ID and uploads a new image version'
    $null = Request PATCH "/api/products/$($product.id)/designs/$($first.id)/availability" @{ isAvailable=$false }
    $null = Request POST '/api/orders' (OrderBody @((Line 'inactive' $first.id))) 400 $false
    $null = Request PATCH "/api/products/$($product.id)/designs/$($second.id)/availability" @{ isAvailable=$false }
    $null = Request POST '/api/orders' (OrderBody @((Line 'none'))) 400 $false
    $listed = @(Request GET '/api/products' $null 200 $false) | Where-Object id -eq $product.id
    Check (-not $listed.canOrder) 'All designs inactive blocks new orders and canOrder is false'
    $oldImageResponse = Invoke-WebRequest -Uri $oldImage -SkipHttpErrorCheck
    Check ([int]$oldImageResponse.StatusCode -eq 200) 'Historical design image still exists after replacement'
    $update = OrderBody @((Line 'a'),(Line 'b')); $update.status = 'awaitingPayment'; $update.customerName = 'Edited customer'
    $updated = Request PUT "/api/orders/$($order.id)" $update
    Check (($updated.items | Where-Object cartId -eq 'a').designName -eq 'Design 1' -and $updated.total -eq 990) 'Metadata edit preserves historical designs despite renamed and disabled catalogue'
    $null = Request DELETE "/api/products/$($product.id)" $null 204
    $afterDelete = Request GET "/api/orders/$($order.id)"
    Check ($afterDelete.items.Count -eq 2 -and ($afterDelete.items | Where-Object cartId -eq 'a').designImageUrl -eq $oldImage) 'Deleting catalogue product does not delete order design snapshots'
    $null = Request PUT "/api/orders/$($order.id)" $update
    $null = Invoke-WebRequest -Uri $oldImage
    Check $true 'Historical order remains editable and image remains accessible after product deletion'
    $list = @(Request GET '/api/orders')
    Check (@($list | Where-Object id -eq $order.id).Count -eq 0 -and @($list | Where-Object id -eq $legacy.id).Count -eq 1) 'Shared order list includes paid legacy order and excludes unpaid design order'
    Write-Output "SUCCESS: $($passed.Count) checks passed; no production database, Stripe or email provider used."
}
finally {
    if ($null -ne $api -and -not $api.HasExited) { Stop-Process -Id $api.Id -Force }
    if ($started) { & docker stop --time 5 $container | Out-Null }
    Pop-Location
    Write-Output "Isolated run artifacts: $scratch"
}
