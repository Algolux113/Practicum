using System.Text.Json;
using System.Text.Json.Serialization;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Practicum.Contracts;
using Practicum.Events.Application.Services;

namespace Practicum.Events.Infrastructure.Messaging;

internal sealed class BookingMessageSubscriber(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    KafkaTopicInitializer topicInitializer,
    ILogger<BookingMessageSubscriber> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);
    private static readonly JsonSerializerOptions CommandJson = new(JsonSerializerOptions.Web)
    {
        AllowOutOfOrderMetadataProperties = true
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // ExecuteAsync выполняется в фоновом потоке, включая блокирующий Consume.
        try
        {
            await topicInitializer.RetryUntilCreatedAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ConsumeAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Чтение сообщений бронирования прервано. Возобновляем с сохранённых смещений.");
                    await Task.Delay(RetryDelay, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Завершение работы приложения.
        }
    }

    private async Task ConsumeAsync(CancellationToken cancellationToken)
    {
        using var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            GroupId = options.Value.ConsumerGroup,
            AutoOffsetReset = AutoOffsetReset.Earliest,
            AllowAutoCreateTopics = false,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false
        }).Build();

        try
        {
            consumer.Subscribe([KafkaTopics.BookingConfirmed, KafkaTopics.BookingSeatCommands]);
            while (!cancellationToken.IsCancellationRequested)
            {
                ConsumeResult<Ignore, string> record;
                try
                {
                    record = consumer.Consume(cancellationToken);
                }
                catch (ConsumeException ex) when (!ex.Error.IsFatal && !cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("Временная ошибка Kafka при чтении команд и подтверждений ({Code}): {Reason}",
                        ex.Error.Code, ex.Error.Reason);
                    await Task.Delay(RetryDelay, cancellationToken);
                    continue;
                }

                await HandleAsync(record, cancellationToken);
                consumer.Commit(record);
            }
        }
        finally
        {
            consumer.Close();
        }
    }

    private async Task HandleAsync(ConsumeResult<Ignore, string> record, CancellationToken cancellationToken)
    {
        try
        {
            if (record.Topic == KafkaTopics.BookingSeatCommands)
            {
                var command = DeserializeCommand(record.Message?.Value);
                if (command is null || command.BookingId == Guid.Empty || command.EventId == Guid.Empty)
                {
                    logger.LogWarning("Пропущена неполная команда Kafka {Offset}.", record.TopicPartitionOffset);
                    return;
                }

                await using var scope = scopeFactory.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<BookingSeatHandler>();
                switch (command)
                {
                    case ReserveSeats reserve:
                        await handler.HandleAsync(reserve, cancellationToken);
                        break;
                    case CheckBookingCompletion check:
                        await handler.HandleAsync(check, cancellationToken);
                        break;
                    case ReleaseSeats release:
                        await handler.HandleAsync(release, cancellationToken);
                        break;
                }
            }
            else
            {
                await HandleConfirmationAsync(record, cancellationToken);
            }
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Пропущено некорректное сообщение Kafka {Offset}.", record.TopicPartitionOffset);
        }
    }

    private static BookingSeatCommand? DeserializeCommand(string? json)
    {
        if (json is null)
            return null;

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        if (root.TryGetProperty("command", out _))
            return root.Deserialize<BookingSeatCommand>(CommandJson);

        // Команды, опубликованные до смены контракта, могут оставаться в топике.
        var legacy = root.Deserialize<LegacySeatCommand>(JsonSerializerOptions.Web)!;
        return legacy.Cancel
            ? new ReleaseSeats(legacy.BookingId, legacy.EventId)
            : new ReserveSeats(legacy.BookingId, legacy.EventId);
    }

    private sealed record LegacySeatCommand(Guid BookingId, Guid EventId, [property: JsonRequired] bool Cancel);

    private async Task HandleConfirmationAsync(ConsumeResult<Ignore, string> record, CancellationToken cancellationToken)
    {
        var confirmation = record.Message?.Value is { } json
            ? JsonSerializer.Deserialize<BookingConfirmed>(json, JsonSerializerOptions.Web)
            : null;

        if (confirmation is null || confirmation.BookingId == Guid.Empty || confirmation.EventId == Guid.Empty ||
            confirmation.UserId == Guid.Empty || confirmation.SeatCount <= 0 || confirmation.ConfirmedAt == default)
        {
            logger.LogWarning("Пропущено неполное сообщение Kafka {Offset}.", record.TopicPartitionOffset);
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<BookingConfirmationHandler>();
        var result = await handler.HandleAsync(confirmation, cancellationToken);

        if (result == BookingConfirmationResult.EventNotFound)
            logger.LogWarning("Бронь {BookingId} пропущена: событие {EventId} не найдено.",
                confirmation.BookingId, confirmation.EventId);
        else if (result == BookingConfirmationResult.InsufficientSeats)
            logger.LogWarning("Бронь {BookingId} пропущена: у события {EventId} недостаточно мест ({SeatCount}).",
                confirmation.BookingId, confirmation.EventId, confirmation.SeatCount);
    }
}
