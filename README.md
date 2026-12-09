# Event & Booking API

Учебный проект на C# и .NET 11: три сервиса для пользователей, событий и бронирований. У каждого сервиса своя база PostgreSQL.

[Дорожная карта развития](ROADMAP.md)

## Что посмотреть в первую очередь

Бронирование создаётся в статусе `Pending`. Сервис Events резервирует место, а Bookings подтверждает бронь только после получения результата через Kafka. Transactional Outbox сохраняет изменение состояния и исходящее сообщение в одной транзакции. При отмене место возвращается один раз, даже если команда доставлена повторно.

Этот сценарий можно пройти в Swagger или проверить сквозными тестами. Ниже описаны запуск через Docker Compose и детали обмена сообщениями.

[![Microservices CI](https://github.com/Algolux113/Practicum/actions/workflows/dotnet.yml/badge.svg?branch=main)](https://github.com/Algolux113/Practicum/actions/workflows/dotnet.yml)

## Архитектура и Swagger

![Users, Events и Bookings с отдельными базами PostgreSQL; обмен через Kafka в режиме KRaft](portfolio/architecture.png)

[Users — регистрация и вход](portfolio/swagger-users.png) ·
[Events — управление событиями](portfolio/swagger-events.png) ·
[Bookings — создание, просмотр и отмена брони](portfolio/swagger-bookings.png)

<details>
<summary>Посмотреть скриншоты Swagger</summary>

![Swagger Users: регистрация, вход и кнопка Authorize](portfolio/swagger-users.png)

![Swagger Events: операции CRUD и защищённые эндпоинты](portfolio/swagger-events.png)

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

## Спринт 9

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

### Запуск в Docker

Запустите Docker с Compose и выполните из корня репозитория:

```powershell
docker compose up --build -d --wait
docker compose ps
```

Compose запускает три API, отдельную базу PostgreSQL для каждого и Kafka в режиме
KRaft без ZooKeeper. Один узел совмещает роли брокера и контроллера; такая
конфигурация предназначена только для локального стенда.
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

## Сборка и сквозные тесты

Требуются .NET SDK 11, Docker с Compose и Python 3.10+. Версия SDK выбирается
через `global.json`. Для создания миграций используйте `dotnet-ef` версии 11.x.

```powershell
dotnet build
dotnet test Tests/Unit/Practicum.UnitTests.csproj
$env:USERS_ALLOW_ADMIN_REGISTRATION = 'true'
docker compose up --build -d --wait
python Tests/EndToEnd/test_microservices.py
Remove-Item Env:USERS_ALLOW_ADMIN_REGISTRATION
docker compose up -d --force-recreate users
```

Набор .NET проверяет правила домена, `BookingService`, обработчики команд Kafka,
фильтрацию, пагинацию и валидацию Events, регистрацию, JWT и формат ошибок. Тесты
EF Core с InMemory проверяют сценарии приложения и повтор транзакционной операции
при конфликте. Для запуска набора .NET достаточно SDK. Для сквозного прогона
используйте отдельный тестовый стек, как в примере выше. В CI флаг временно
включается только на шаге запуска этого стека.
CI сохраняет отчёт о покрытии юнит-тестов в артефакт `unit-test-coverage`.
Сквозные тесты в этот процент не входят. Локально отчёт можно собрать командой
`dotnet test Tests/Unit/Practicum.UnitTests.csproj --collect "Code Coverage;Format=Cobertura"`.

Сквозные тесты проверяют отдельные миграции и запросы на PostgreSQL, HTTP и Swagger,
лимит при параллельных бронях, конкуренцию за последнее место, отмену и повторную
доставку через Kafka. Проверки общей базы прежнего монолита заменены сценариями
отдельных баз и обмена сообщениями. На Linux можно
использовать `python3`. GitHub Actions собирает решение, запускает юнит-тесты
и поднимает отдельный стек с PostgreSQL и Kafka. Для проверки восстановления отправки
после сбоя задайте `TEST_KAFKA_OUTAGE=1` перед запуском тестов на отдельном стеке.
Этот сценарий временно останавливает Kafka.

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
