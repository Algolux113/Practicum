# AGENTS.md

## Ветки и pull requests

- Делайте изменения в отдельной ветке. Не отправляйте коммиты напрямую в `main`.
- Открывайте PR в `main`. Не сливайте PR без явного разрешения владельца репозитория.

## Команды

Выполняйте команды из корня репозитория. Решение использует .NET SDK 11,
версия выбирается через `global.json`. Целевая платформа всех проектов —
`net11.0`. Для миграций используйте `dotnet-ef` версии 11.x.

- Сборка: `dotnet build`.
- Юнит-тесты: `dotnet test Tests/Unit/Practicum.UnitTests.csproj`.
- Запуск стека: `docker compose up --build -d --wait`.
- Сквозные тесты на запущенном стеке: `python Tests/EndToEnd/test_microservices.py`
  (на Linux также `python3`). Тесты требуют Python 3.10+, Kafka и PostgreSQL.
- Остановка стека с сохранением данных: `docker compose down`.
- Новая миграция, например для Events:
  `dotnet ef migrations add <Name> --project Services/Events/Infrastructure --startup-project Services/Events/Presentation --context EventsDbContext`.

## Границы сервисов

- `Services/Users` обслуживает регистрацию и вход, хеширует пароли и выдаёт JWT.
- `Services/Events` обслуживает CRUD событий и хранит остаток мест.
- `Services/Bookings` создаёт, читает и отменяет брони.
- `Contracts` содержит публичные сообщения Kafka и имена трёх топиков:
  `ReserveSeats` и `ReleaseSeats` в `booking-seat-commands`,
  `BookingSeatResult` в `booking-seat-results` и `BookingConfirmed`
  в `booking-confirmed`.
  У сервисов отдельные базы PostgreSQL. Межсервисные ссылки хранятся как UUID.
  Прямых HTTP-вызовов между сервисами в сценарии бронирования нет.

В каждом сервисе `Domain` содержит модели и правила. `Application` описывает
сценарии и порты, `Infrastructure` реализует доступ к данным и Kafka,
`Presentation` содержит контроллеры, middleware и сборку приложения.
Каждый API применяет миграции своего `DbContext` на старте.
Таблицы и колонки PostgreSQL именуются в `snake_case`.

## Бронирование и Kafka

- Bookings сохраняет `Pending` и команду резервирования одной транзакцией.
  Events применяет команду и сохраняет резерв и результат одной транзакцией.
  По результату Bookings устанавливает `Confirmed` или `Rejected`.
- При переходе к `Confirmed` Bookings сохраняет `BookingConfirmed` вместе
  со статусом. Записи outbox публикуются после коммита с ключом `EventId` и
  удаляются после подтверждения Kafka.
- При отмене Events возвращает место только для активного резерва по
  `BookingId`. Повторные команды и подтверждения обрабатываются идемпотентно.
- Events создаёт топики. Подписчики Events и Bookings используют отдельные
  группы, создают scope на сообщение и фиксируют смещение после обработки.

## HTTP и стиль

- Users выпускает JWT. Все сервисы используют общие секрет, издатель и
  аудиторию. Запись событий требует роли `Admin`, бронирования требуют JWT,
  а идентификатор владельца берётся из claim `sub`.
- Контроллеры оставляйте тонкими. Согласуйте `ProblemDetails`, middleware
  и `ProducesResponseType` при изменении статусов или доменных исключений.
- Сообщения коммитов, комментарии, XML-документация и сообщения об ошибках
  пишутся по-русски. Используйте существующие соглашения C# и сохраняйте
  разделение слоёв.
