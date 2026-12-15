# Event & Booking API

Учебный проект на C# и .NET 11: три сервиса для пользователей, событий и бронирований. У каждого сервиса своя база PostgreSQL.

[Кэширование в Events](#кэширование-в-events) · [Дорожная карта развития](ROADMAP.md)

## Что посмотреть в первую очередь

Бронирование создаётся в статусе `Pending`. Сервис Events резервирует место, а Bookings подтверждает бронь только после получения результата через Kafka. Transactional Outbox сохраняет изменение состояния и исходящее сообщение в одной транзакции. При отмене место возвращается один раз, даже если команда доставлена повторно.

Этот сценарий можно пройти в Swagger или проверить сквозными тестами. Ниже описаны запуск через Docker Compose и детали обмена сообщениями.

[![Microservices CI](https://github.com/Algolux113/Practicum/actions/workflows/dotnet.yml/badge.svg?branch=main)](https://github.com/Algolux113/Practicum/actions/workflows/dotnet.yml)

## Архитектура и Swagger

![Users, Events и Bookings с отдельными базами PostgreSQL, Kafka KRaft и Redis для чтения в Events](portfolio/architecture.png)

[Исходник схемы](portfolio/architecture.html)

[Users — регистрация и вход](portfolio/swagger-users.png) ·
[Events — карточка, топ-10 и управление событиями](portfolio/swagger-events.png) ·
[Bookings — создание, просмотр и отмена брони](portfolio/swagger-bookings.png)

<details>
<summary>Посмотреть скриншоты Swagger</summary>

![Swagger Users: регистрация, вход и кнопка Authorize](portfolio/swagger-users.png)

![Swagger Events: публичные запросы и операции CRUD](portfolio/swagger-events.png)

![Swagger Bookings: создание, просмотр и отмена брони](portfolio/swagger-bookings.png)

![Swagger Bookings: POST /events/{id}/book, заголовок Idempotency-Key и ответы операции](portfolio/swagger-booking-create.png)

</details>

**Пример в Swagger:** в [Bookings](http://localhost:5103/swagger/) раскройте
`POST /events/{id}/book`, нажмите **Try it out** и укажите UUID события
и необязательный заголовок `Idempotency-Key` (например, `demo-booking-1`).
Для выполнения запроса войдите через **Authorize** с JWT обычного пользователя.

| Ответ | Что означает |
| --- | --- |
| `202 Accepted` | Запрос принят. Следите за статусом по `GET /bookings/{id}`; повтор с тем же ключом и событием возвращает ту же бронь. |
| `401 Unauthorized` | Нет действительного JWT. Ответ содержит `ProblemDetails` и заголовок `WWW-Authenticate`. |
| `409 Conflict` | Например, тот же пользователь применил ключ к другому событию. Ответ содержит `ProblemDetails`. |

Полный сценарий с созданием тестового события описан в разделе
[«Проверка бронирования через Swagger»](#проверка-бронирования-через-swagger).

## Сервисы и данные

В `Practicum.slnx` входят три ASP.NET Core API. У каждого свои проекты
`Domain`, `Application`, `Infrastructure` и `Presentation`. Внутри сервиса
`Application` зависит от `Domain`, `Infrastructure` реализует порты
`Application`, а `Presentation` собирает приложение и публикует HTTP API.

| Сервис | Ответственность | База PostgreSQL в Docker | Swagger |
| --- | --- | --- | --- |
| [Users](Services/Users) | Регистрация, вход, хеширование паролей и выдача JWT | `users-db:5432/users` | [localhost:5101](http://localhost:5101/swagger/) |
| [Events](Services/Events) | CRUD событий и учёт мест. Запись доступна роли `Admin` | `events-db:5432/events` | [localhost:5102](http://localhost:5102/swagger/) |
| [Bookings](Services/Bookings) | Создание, чтение и отмена броней с проверкой JWT | `bookings-db:5432/bookings` | [localhost:5103](http://localhost:5103/swagger/) |

Каждый API применяет свои миграции из `Infrastructure/Migrations` при старте.
Строка подключения задаётся через `ConnectionStrings__DefaultConnection`.
Для межсервисных ссылок Bookings хранит `UserId` и `EventId` как UUID.
Токен выдаёт Users через `POST /auth/login`. У всех трёх сервисов должны совпадать
`Jwt:Secret`, `Jwt:Issuer` и `Jwt:Audience`. Их можно задать переменными
окружения `Jwt__Secret`, `Jwt__Issuer` и `Jwt__Audience`. Учебный секрет
предусмотрен в окружении `Development`. Для остальных окружений задайте общий
секрет длиной не менее 32 байт в UTF-8. Bookings определяет владельца по claim
`sub`. Events использует claim `role` для проверки роли `Admin` на
`POST /events`, `PUT /events/{id}` и `DELETE /events/{id}`.

### Поток `BookingConfirmed`

1. Bookings сохраняет бронь `Pending` вместе с командой `ReserveSeats` для топика
   `booking-seat-commands`.
2. Events обрабатывает команду, резервирует место и уменьшает доступный остаток.
   Резерв и запись результата сохраняются одной транзакцией. Если мест нет
   или событие отсутствует, удалено либо уже началось, Events отправляет отказ
   в топик `booking-seat-results`.
3. Bookings переводит бронь в `Confirmed` после успешного резерва или в
   `Rejected` после отказа. При подтверждении он сохраняет статус и
   `BookingConfirmed` в одной транзакции, а затем публикует событие в
   `booking-confirmed`. Events фиксирует обработку подтверждения по `BookingId`.
4. При отмене Bookings сохраняет `Cancelled` вместе с командой `ReleaseSeats`.
   Events возвращает место для этой брони один раз. Повторный запрос
   резервирования после отмены не восстанавливает бронь.

Для сообщений ключом Kafka служит `EventId`. Записи на отправку сохраняются
в PostgreSQL до подтверждения Kafka. Контракты и топики определены в
[`Practicum.Contracts`](Contracts).
Users, Events и Bookings работают без прямых HTTP-вызовов между собой.

При обновлении существующей базы команды резервирования добавляются для
старых броней `Pending`. У ранее обработанных подтверждений история Events
хранит только идентификатор брони, поэтому их отмена может потребовать сверки
остатка вручную.

При поэтапном обновлении сначала обновите все экземпляры Events, затем
Bookings. Новый подписчик Events читает команды обоих форматов: с полем
`command` (`reserve` или `release`) и со старым полем `cancel`.

Bookings и Events по умолчанию подключаются к `localhost:9092`. Для запуска
в сети Docker задайте `Kafka__BootstrapServers=kafka:29092`. Группы потребителей
по умолчанию — `practicum-events` и `practicum-bookings`. Для каждого сервиса
группу можно переопределить через `Kafka__ConsumerGroup`. При старте Events создаёт топики с тремя
разделами и коэффициентом репликации 1. При недоступности Kafka API
запускается, а подписчик повторяет подключение.

### Повтор запроса и завершение брони

Для безопасного повтора `POST /events/{id}/book` передайте заголовок
`Idempotency-Key` (до 128 символов) и повторно используйте его для той же операции.
Сервис возвращает ту же бронь с её текущим статусом; тот же ключ для другого
события возвращает 409. Без заголовка запрос по-прежнему создаёт новую бронь.

Bookings периодически сверяет `Pending` и `Confirmed` с Events через Kafka.
Для `Pending` Events повторно отправляет результат сохранённого резерва без
повторного списания места. После окончания события подтверждённая бронь
переходит в `Completed`, остаётся в истории и перестаёт занимать слот лимита.
Статус обновляется асинхронно; при недоступности Kafka переход откладывается.
При поэтапном обновлении обновите Events до Bookings.

## Кэширование в Events

Events использует Redis и Cache-Aside для двух публичных запросов. При попадании
сервис возвращает DTO из кэша. При промахе он читает PostgreSQL, преобразует
результат в DTO и пытается заполнить кэш. В Redis хранятся JSON-представления DTO,
сериализованные через `System.Text.Json`.

`ICacheService` находится в Application, а `RedisCacheService` — в Infrastructure.
Events переиспользует один `IConnectionMultiplexer` на экземпляр приложения.
PostgreSQL остаётся источником данных для резервирования. В карточке и топе поле
`availableSeats` служит для отображения. Bookings запрашивает резерв через Kafka,
и Events принимает решение по данным PostgreSQL.

| Ключ | Назначение | TTL по умолчанию |
| --- | --- | --- |
| `event:{id}` | Карточка мероприятия | 300 секунд |
| `events:top10` | Топ-10 популярных мероприятий | 60 секунд |

Независимые TTL учитывают разные способы актуализации. Карточка удаляется из
кэша при изменении, поэтому её TTL в 300 секунд служит запасным ограничением
на срок хранения. Топ пересчитывается при промахе после истечения TTL.
Интервал в 60 секунд ограничивает возраст рейтинга без пересчёта при каждой
брони. Эти значения задают политику кэша.

### Публичные запросы Events

`GET /events/{id}` возвращает `200 OK` и одну карточку `EventResponse`.
Отсутствующее или удалённое мероприятие при чтении из PostgreSQL даёт
`404 ProblemDetails`. Такой результат в кэш не записывается.

```powershell
curl.exe http://localhost:5102/events/00000000-0000-0000-0000-000000000001
```

Пример `200 OK` для существующей карточки:

```json
{
  "id": "00000000-0000-0000-0000-000000000001",
  "title": "Вечер джаза",
  "description": null,
  "startAt": "2027-01-15T14:00:00Z",
  "endAt": "2027-01-15T16:00:00Z",
  "totalSeats": 10,
  "availableSeats": 2
}
```

`GET /events/top` доступен без JWT. Он возвращает `200 OK` и массив из
не более чем 10 карточек. PostgreSQL вычисляет долю занятых мест
`(totalSeats - availableSeats) / totalSeats` числовым делением, сортирует её
по убыванию и при равенстве использует `id` по возрастанию. Удалённые мероприятия
и записи с неположительной вместимостью исключаются. Завершившиеся мероприятия
могут попасть в рейтинг. При отсутствии результатов возвращается и кэшируется
пустой массив `[]`.

```powershell
curl.exe http://localhost:5102/events/top
```

Пример `200 OK`, если в рейтинге одно мероприятие:

```json
[
  {
    "id": "00000000-0000-0000-0000-000000000001",
    "title": "Вечер джаза",
    "description": null,
    "startAt": "2027-01-15T14:00:00Z",
    "endAt": "2027-01-15T16:00:00Z",
    "totalSeats": 10,
    "availableSeats": 2
  }
]
```

### Инвалидация и отказоустойчивость

Events пытается удалить карточку из Redis после фиксации PostgreSQL. Это
относится к созданию, изменению и удалению через HTTP, к резервированию и
освобождению мест через Kafka, а также к обработке старого подтверждения,
которое само резервирует места. Повтор успешно обработанной команды может
повторно удалить ключ без повторного изменения мест. `CheckBookingCompletion`
проверяет завершение мероприятия без изменения остатка. Топ-10 актуализируется
по TTL.

При ожидаемом сбое Redis чтение идёт через PostgreSQL, а неудачные `SET` или
`DEL` журналируются. После фиксации PostgreSQL отмена HTTP-запроса или
остановка подписчика не прерывает попытку удалить ключ. У попытки сохраняется
тайм-аут. Подписчик Kafka подтверждает сообщение после завершения обработчика.
Например, при `NOREPLICAS` Redis может отвечать на чтение и отклонять
`SET` и `DEL`. Events сохраняет успешный бизнес-результат.

Адаптер отдельно обрабатывает ошибки соединения и тайм-ауты, а также
типизированные ответы `NOREPLICAS`, `READONLY`, `LOADING`, `MASTERDOWN`,
`CLUSTERDOWN`, `TRYAGAIN`, `OOM`, `BUSY` и `MISCONF`. `WRONGTYPE` при
чтении и нечитаемый JSON считаются промахом. Отмена до фиксации, явные ошибки
аутентификации или ACL, некорректные команды и неизвестные категории ошибок
передаются вызывающему коду. Некорректные настройки Redis выявляются при запуске.

По умолчанию `ConnectTimeout` составляет 1000 мс, `ConnectRetry` — 1,
`AsyncTimeout` и `SyncTimeout` — 500 мс. `BacklogPolicy.FailFast` отключает
накопление команд при разрыве соединения. `AbortOnConnectFail=false` позволяет
запустить Events при недоступном Redis, а клиент восстанавливает соединение
после его появления. Первое обращение может включать ожидание подключения.
При промахе запрос может последовательно ждать ответа на `GET` и `SET`.

Кэш и PostgreSQL согласованы в конечном счёте. Если удалить ключ не удалось,
старая карточка может остаться до истечения оставшегося TTL. Параллельное
чтение может взять прежний снимок до фиксации и записать его после инвалидации,
назначив новый TTL. Операции бронирования во всех случаях проверяют остаток
в PostgreSQL.

## Запуск

### Запуск в Docker

Запустите Docker с Compose и выполните из корня репозитория:

```powershell
docker compose up --build -d --wait
docker compose ps
```

Compose запускает три API, отдельную базу PostgreSQL для каждого, Kafka в режиме
KRaft и Redis 7.2 для Events. Один узел Kafka совмещает роли брокера и
контроллера. Такая конфигурация предназначена для локального стенда.

Redis доступен Events по `redis:6379` во внутренней сети Compose, без
публикации порта на хосте. Compose задаёт `Redis__ConnectionString` и проверяет
готовность Redis командой `redis-cli ping`. Events может стартовать независимо
от Redis. Общая команда `docker compose up --wait` ждёт готовности всех
запущенных сервисов, включая Redis. TTL можно настроить через
`Redis__EventTtlSeconds` и `Redis__TopEventsTtlSeconds`.
У каждого API свой многоступенчатый Dockerfile. В SDK-образе сервис собирается,
а в итоговый ASP.NET Runtime-образ копируется только результат публикации.
Swagger доступен на портах 5101 (Users), 5102 (Events) и 5103 (Bookings) по
пути `/swagger/`. Порты привязаны к localhost. При необходимости их можно
переопределить через `USERS_PORT`, `EVENTS_PORT` и `BOOKINGS_PORT`, а порт
внешнего подключения к Kafka — через `KAFKA_PORT`.

Все API получают одинаковые настройки JWT из `JWT_SECRET`, `JWT_ISSUER` и
`JWT_AUDIENCE`. По умолчанию используются учебные значения окружения
`Development`. Команда `docker compose down` останавливает стек и сохраняет
данные в именованных томах.

Если вы запускали версию с ZooKeeper, выполните
`docker compose up --build -d --wait --remove-orphans`: Compose удалит прежний
контейнер ZooKeeper, но сохранит его тома и данные PostgreSQL. Kafka запустится
с новым именованным томом `kafka-kraft-data`. Старые сообщения и позиции
потребителей автоматически не переносятся. Если они нужны, сохраните старые
тома и запланируйте перенос отдельно. Не используйте `docker compose down -v`
для перехода: эта команда удалит и тома PostgreSQL.

Для локального стенда задан постоянный идентификатор кластера. При создании
нового тома его можно переопределить через `KAFKA_KRAFT_CLUSTER_ID`, получив
значение командой `docker run --rm confluentinc/cp-kafka:7.6.1 kafka-storage random-uuid`.
Не меняйте идентификатор после инициализации тома.

### Проверка бронирования через Swagger

По умолчанию регистрация администратора отключена, даже в `Development`.
Для ручной проверки **только в изолированном локальном стенде** временно
задайте `USERS_ALLOW_ADMIN_REGISTRATION=true` перед запуском Docker Compose.
После создания тестового администратора снимите переменную и пересоздайте Users.
Вне `Development` регистрация администратора запрещена при любом значении флага.

1. В Users зарегистрируйте две тестовые учётные записи через
   `POST /auth/register` с ролями `Admin` и `User`. Для каждой вызовите
   `POST /auth/login` и сохраните полученный JWT.
2. В Events нажмите **Authorize** и вставьте токен администратора. Вызовите
   `POST /events` с датами начала и окончания в будущем и `totalSeats: 3`.
   Скопируйте идентификатор события и проверьте через `GET /events/{id}`, что
   `availableSeats` равно 3.
3. В Bookings авторизуйтесь токеном обычного пользователя и вызовите
   `POST /events/{id}/book`. Ожидается `202 Accepted`. Скопируйте идентификатор
   брони и опрашивайте `GET /bookings/{id}`, пока статус не станет `Confirmed`.
4. Повторите `GET /events/{id}` в Events. После резервирования
   `availableSeats` равно 2. В Bookings отмените подтверждённую бронь через
   `DELETE /bookings/{id}` и дождитесь, пока в Events снова станет 3 места.

### Локальный запуск сервисов через .NET

Создайте базы `users`, `events` и `bookings` на PostgreSQL. По умолчанию
сервисы ожидают PostgreSQL на `localhost:5432`. Запустите команды в отдельных
терминалах. В окружении `Development` у всех трёх сервисов один учебный JWT-ключ,
а Swagger UI доступен по пути `/swagger/` на указанном порту.

```powershell
dotnet run --project Services/Users/Presentation -- --environment Development --urls http://localhost:5101
dotnet run --project Services/Events/Presentation -- --environment Development --urls http://localhost:5102
dotnet run --project Services/Bookings/Presentation -- --environment Development --urls http://localhost:5103
```

Для обмена сообщениями при запуске через .NET потребуется Kafka на
`localhost:9092`. Её можно поднять командой `docker compose up -d --wait kafka`.
Для кэширования при прямом запуске Events задайте `Redis__ConnectionString`
с адресом Redis, доступным с хоста. Значение по умолчанию — `localhost:6379`.

## Сборка и сквозные тесты

Требуются .NET SDK 11, Docker с Compose и Python 3.10+. Версия SDK задаётся
через `global.json`. Для сквозных тестов используйте отдельный проект Compose
с собственными базами, Redis и Kafka. Запустите команды из корня репозитория
в отдельном терминале PowerShell. На Linux используйте `python3`.

```powershell
dotnet build Practicum.slnx
dotnet test Tests/Unit/Practicum.UnitTests.csproj

$env:COMPOSE_PROJECT_NAME = "practicum-sprint10-redis-regression-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$env:USERS_PORT = '15101'
$env:EVENTS_PORT = '15102'
$env:BOOKINGS_PORT = '15103'
$env:KAFKA_PORT = '19092'
$env:USERS_ALLOW_ADMIN_REGISTRATION = 'true'
$env:TEST_KAFKA_OUTAGE = '1'
$env:TEST_REDIS_INVALIDATION = '1'
$env:TEST_REDIS_WRITE_FAILURES = '1'

docker compose up --build -d --wait --wait-timeout 180
try {
    python Tests/EndToEnd/test_microservices.py
    python Tests/EndToEnd/test_redis_write_failures.py
} finally {
    docker compose down
}
```

Модульные тесты покрывают правила домена, сценарии приложения, повторы при
конкурентном изменении данных, классификацию ошибок Redis, отмену и инвалидацию
после сохранения. Основные E2E проверяют миграции, публичные и защищённые HTTP
маршруты, Swagger, конкуренцию за последнее место, лимит броней, отмену,
идемпотентность и обновление карточки при обработке Kafka.

- `TEST_KAFKA_OUTAGE=1` включает временную остановку Kafka и проверку восстановления доставки команд.
- `TEST_REDIS_INVALIDATION=1` включает остановку Redis, обновление события, чтение из PostgreSQL и проверку старой карточки после восстановления Redis.
- `TEST_REDIS_WRITE_FAILURES=1` включает регрессии HTTP и Kafka при `NOREPLICAS`. Тесты временно меняют настройку тестового Redis и восстанавливают её после проверки.

Для топ-10 нужен отдельный Compose-проект с пустой базой Events и Redis.
`compose.top-events-test.yaml` включает `pg_stat_statements`, чтобы проверить
выполненную PostgreSQL сортировку, ограничение и число возвращённых строк.
Тот же файл позволяет уменьшить TTL топа на тестовом стенде. Следующие команды
выполните из отдельного терминала:

```powershell
$env:COMPOSE_PROJECT_NAME = "practicum-sprint10-topcheck-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$env:EVENTS_PORT = '15202'
$env:KAFKA_PORT = '19292'
$env:TEST_TOP_EVENTS = '1'
$env:TEST_TOP_EVENTS_TTL_SECONDS = '15'

docker compose -f compose.yaml -f Tests/EndToEnd/compose.top-events-test.yaml up --build -d --wait --wait-timeout 180 events redis
try {
    python Tests/EndToEnd/test_top_events.py
} finally {
    docker compose -f compose.yaml -f Tests/EndToEnd/compose.top-events-test.yaml down
}
```

Тест топ-10 проверяет публичный маршрут, порядок при равной популярности,
лимит, пустой кэшируемый результат, попадание без PostgreSQL, естественное
истечение TTL и восстановление кэша после остановки Redis. Значение 15 секунд
используется только на тестовом стенде. Для проверки обычного TTL задайте
`TEST_TOP_EVENTS_TTL_SECONDS=60`.

GitHub Actions настроен запускать сборку, unit-тесты и оба E2E-стенда при PR
в `main`. Отчёт о покрытии unit-тестами сохраняется в артефакт
`unit-test-coverage`. Локально его можно получить командой
`dotnet test Tests/Unit/Practicum.UnitTests.csproj --collect "Code Coverage;Format=Cobertura"`.

Локально проверены 176 unit-тестов, 13 основных E2E,
2 регрессии `NOREPLICAS` и интеграционный тест топ-10. Сборка завершилась
без ошибок, с 10 известными предупреждениями `NU1903`. Для изменений
спринта №10 запуск GitHub Actions ещё не подтверждён.

## Ошибки HTTP API

В каждом API доменные ошибки обрабатывает
`Presentation/Middlewares/GlobalExceptionHandlingMiddleware.cs`.
Ошибки модели и доменные ошибки возвращаются как `ProblemDetails`
с полями `type`, `title`, `status`, `detail` и `instance`.

| Статус | Примеры |
| --- | --- |
| `400 Bad Request` | Некорректные поля или параметры запроса |
| `401 Unauthorized` | Отсутствующий или недействительный JWT |
| `403 Forbidden` | Недостаточно прав или бронь принадлежит другому пользователю |
| `404 Not Found` | Событие или бронь отсутствует |
| `409 Conflict` | Логин занят, превышен лимит активных броней, ключ идемпотентности использован для другого события или возник конфликт записи |

Для удаления события сначала освободите его занятые места. Пока Events
обрабатывает отмену брони, удаление возвращает `409 Conflict`. Длина логина
при регистрации ограничена 100 символами.

Пустые ответы `401` и `403` дополняются телом `ProblemDetails` с типом
`application/problem+json`. JWT сохраняет стандартный заголовок
`WWW-Authenticate` в ответе `401`. Ошибки, у которых уже есть тело, не
перезаписываются. При добавлении доменной ошибки обновляйте её отображение
в middleware и `ProducesResponseType` соответствующего контроллера.
