# Запускайте из корня репозитория на отдельном Compose-проекте с пустой Events DB и Redis.
# Для проверки SQL включите журналирование Microsoft.EntityFrameworkCore.Database.Command=Information.
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^practicum-sprint10-topcheck(?:-[a-z0-9]+)?$')]
    [string] $ComposeProject,
    [int] $EventsPort = 15102
)

$ErrorActionPreference = 'Stop'
$key = 'events:top10'

function Invoke-Compose {
    docker compose -p $ComposeProject @args
    if ($LASTEXITCODE -ne 0) { throw "Команда Compose завершилась ошибкой: $($args -join ' ')" }
}

function Invoke-Sql([string] $sql) {
    Invoke-Compose exec -T events-db psql -U postgres -d events -v ON_ERROR_STOP=1 -At --command $sql
}

function Invoke-Redis {
    Invoke-Compose exec -T redis redis-cli --raw @args
}

function Assert-Check([bool] $valid, [string] $scenario) {
    if (-not $valid) { throw "Проверка не прошла: $scenario" }
    Write-Output "Проверено: $scenario"
}

function Get-Json([string] $path) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $response = Invoke-WebRequest -Uri "http://127.0.0.1:$EventsPort$path" -TimeoutSec 10
    $timer.Stop()
    $json = [Text.Encoding]::UTF8.GetString($response.RawContentStream.ToArray())
    [pscustomobject]@{
        Data = ConvertFrom-Json -InputObject $json -NoEnumerate
        Json = $json
        ElapsedMs = $timer.Elapsed.TotalMilliseconds
    }
}

function Event-Id([int] $number) { '00000000-0000-0000-0000-{0:D12}' -f $number }

function Assert-Ranking($items, [int[]] $expected) {
    $actualIds = @($items | ForEach-Object { $_.id })
    $expectedIds = @($expected | ForEach-Object { Event-Id $_ })
    Assert-Check (($actualIds -join ',') -eq ($expectedIds -join ',')) "порядок ID $($expected -join ', ')"
}

Assert-Check ((Invoke-Sql 'SELECT count(*) FROM events') -eq '0') 'изолированная база пуста'
Assert-Check ((Invoke-Redis EXISTS $key) -eq '0') 'кэш топа пуст'
$empty = Get-Json '/events/top'
Assert-Check ($empty.Json -eq '[]' -and (Invoke-Redis GET $key) -eq '[]') 'публичный HTTP 200 и кэширование пустого массива'

$openApi = (Get-Json '/openapi/v1.json').Data
$topOperation = $openApi.paths.'/events/top'.get
Assert-Check ($null -ne $topOperation.responses.'200' -and -not $topOperation.security -and -not $openApi.security) 'публичный маршрут в OpenAPI'
Assert-Check ($null -ne $openApi.paths.'/events/{id}'.get.responses.'200') 'маршрут карточки в OpenAPI'

$seed = @'
INSERT INTO events (id, version, title, description, start_at, end_at, total_seats, available_seats, is_deleted)
SELECT id, id, title, NULL,
       now() + CASE WHEN n = 1 THEN interval '-2 days' ELSE interval '1 day' END,
       now() + CASE WHEN n = 1 THEN interval '-1 day' ELSE interval '2 days' END,
       total, available, deleted
FROM (
    SELECT n, ('00000000-0000-0000-0000-' || lpad(n::text, 12, '0'))::uuid AS id,
           title, total, available, deleted
    FROM (
        VALUES (1, 'Finished 80 percent', 10, 2, false),
               (2, 'Upcoming 80 percent', 100, 20, false),
               (3, 'Most bookings, 70 percent', 1000, 300, false),
               (4, 'Near half, lower', 2147483645, 1073741823, false),
               (5, 'Near half, higher', 2147483647, 1073741824, false),
               (14, 'Invalid zero capacity', 0, 0, false),
               (15, 'Deleted and full', 10, 0, true)
        UNION ALL
        SELECT n, 'Fixture ' || n::text, 100, 70 + n, false FROM generate_series(6, 13) AS n
    ) AS fixture(n, title, total, available, deleted)
) AS fixture;
'@
Invoke-Sql $seed | Out-Null
Assert-Check ((Get-Json '/events/top').Json -eq '[]') 'пустой кэшированный результат переживает появление данных'
# Удаляем созданный тестом пустой результат перед измерением промаха с заполненной базой.
Invoke-Redis DEL $key | Out-Null

$miss = Get-Json '/events/top'
Assert-Ranking $miss.Data @(1, 2, 3, 5, 4, 6, 7, 8, 9, 10)
$pttl = [int](Invoke-Redis PTTL $key)
Assert-Check ($pttl -ge 57000 -and $pttl -le 60000) 'TTL топа около 60 секунд'
Write-Output ("Промах с прогретыми приложением и Redis: {0:F1} мс. PTTL: {1} мс." -f $miss.ElapsedMs, $pttl)
$example = ConvertTo-Json -InputObject $miss.Data[0] -Compress
Write-Output "Первый элемент фактического HTTP-ответа: $example"

$cardId = Event-Id 2
$card = (Get-Json "/events/$cardId").Data
Assert-Check ($card.id -eq $cardId -and $card.totalSeats -eq 100) 'GUID-маршрут вернул карточку'
Assert-Check (($card.PSObject.Properties.Name -join ',') -eq ($miss.Data[0].PSObject.Properties.Name -join ',')) 'топ и карточка используют одинаковую форму DTO'

$promoted = Event-Id 13
Invoke-Sql "UPDATE events SET available_seats = 0 WHERE id = '$promoted'" | Out-Null
Invoke-Compose pause events-db | Out-Null
try {
    $hit = Get-Json '/events/top'
    Assert-Ranking $hit.Data @(1, 2, 3, 5, 4, 6, 7, 8, 9, 10)
    Write-Output ("Попадание при приостановленной PostgreSQL: {0:F1} мс." -f $hit.ElapsedMs)
}
finally {
    Invoke-Compose unpause events-db | Out-Null
}

$pttlAfterHit = [int](Invoke-Redis PTTL $key)
Assert-Check ($pttlAfterHit -gt 0 -and $pttlAfterHit -lt $pttl) 'попадание не продлевает TTL'
$expiryTimer = [Diagnostics.Stopwatch]::StartNew()
while ((Invoke-Redis EXISTS $key) -eq '1' -and $expiryTimer.Elapsed.TotalSeconds -le 70) {
    Start-Sleep -Seconds 1
}
Assert-Check ((Invoke-Redis EXISTS $key) -eq '0') 'ключ истёк по TTL'
$refreshed = Get-Json '/events/top'
Assert-Ranking $refreshed.Data @(13, 1, 2, 3, 5, 4, 6, 7, 8, 9)
Write-Output ("Запрос после истечения TTL: {0:F1} мс." -f $refreshed.ElapsedMs)

$logs = Invoke-Compose logs --no-color --no-log-prefix events
$sql = ($logs | Select-String 'SELECT e\.id, e\.available_seats' -Context 0,4 |
    Where-Object { ($_.Context.PostContext -join ' ') -match 'ORDER BY.*available_seats' } |
    Select-Object -Last 1)
Assert-Check ($null -ne $sql -and ($sql.Context.PostContext -join ' ') -match
    'WHERE NOT \(e\.is_deleted\) AND e\.total_seats > 0.+ORDER BY round\(.*::numeric.+DESC, e\.id.+LIMIT') 'EF Core выполнил фильтрацию, сортировку и LIMIT в PostgreSQL'
$sql.Line
$sql.Context.PostContext

# Очищаем тестовый ключ перед остановкой, чтобы исключить загрузку прежнего снимка Redis.
Invoke-Redis DEL $key | Out-Null
$eventsId = Invoke-Compose ps -q events
$started = docker inspect --format '{{.State.StartedAt}}' $eventsId
if ($LASTEXITCODE -ne 0) { throw 'Не удалось прочитать время запуска Events.' }
Invoke-Compose stop -t 3 redis | Out-Null
$recovery = [Diagnostics.Stopwatch]::new()
try {
    $offline = Get-Json '/events/top'
    Assert-Ranking $offline.Data @(13, 1, 2, 3, 5, 4, 6, 7, 8, 9)
    Write-Output ("Запрос при остановленном Redis: {0:F1} мс." -f $offline.ElapsedMs)
}
finally {
    $recovery.Start()
    Invoke-Compose start --wait --wait-timeout 30 redis | Out-Null
}

do {
    $recovered = Get-Json '/events/top'
    $found = (Invoke-Redis EXISTS $key) -eq '1'
    if (-not $found) { Start-Sleep -Milliseconds 250 }
} while (-not $found -and $recovery.Elapsed.TotalSeconds -lt 40)
Assert-Check $found 'кэш снова заполняется после запуска Redis'
Assert-Ranking $recovered.Data @(13, 1, 2, 3, 5, 4, 6, 7, 8, 9)
$currentId = Invoke-Compose ps -q events
$currentStart = docker inspect --format '{{.State.StartedAt}}' $currentId
if ($LASTEXITCODE -ne 0) { throw 'Не удалось проверить время запуска Events.' }
Assert-Check ($currentId -eq $eventsId -and $currentStart -eq $started) 'Events сохранил тот же процесс при восстановлении Redis'
Write-Output ("Заполнение кэша после запуска Redis: {0:F1} мс." -f $recovery.Elapsed.TotalMilliseconds)
