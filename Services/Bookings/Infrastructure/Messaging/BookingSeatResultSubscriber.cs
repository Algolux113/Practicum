using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Contracts;

namespace Practicum.Bookings.Infrastructure.Messaging;

internal sealed class BookingSeatResultSubscriber(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    ILogger<BookingSeatResultSubscriber> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ConsumeAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Чтение результатов резервирования будет повторено.");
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
            TopicMetadataRefreshIntervalMs = 5_000,
            EnableAutoCommit = false
        }).Build();
        try
        {
            consumer.Subscribe(KafkaTopics.BookingSeatResults);
            while (!cancellationToken.IsCancellationRequested)
            {
                ConsumeResult<Ignore, string> record;
                try
                {
                    record = consumer.Consume(cancellationToken);
                }
                catch (ConsumeException ex) when (!ex.Error.IsFatal && !cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning("Временная ошибка Kafka при чтении результатов резервирования ({Code}): {Reason}",
                        ex.Error.Code, ex.Error.Reason);
                    await Task.Delay(RetryDelay, cancellationToken);
                    continue;
                }

                BookingSeatResult? result = null;
                try
                {
                    if (record.Message?.Value is { } json)
                        result = JsonSerializer.Deserialize<BookingSeatResult>(json, JsonSerializerOptions.Web);
                }
                catch (JsonException ex)
                {
                    logger.LogWarning(ex, "Некорректный результат резервирования {Offset}.", record.TopicPartitionOffset);
                }

                if (result is not null && result.BookingId != Guid.Empty && result.EventId != Guid.Empty)
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var bookings = scope.ServiceProvider.GetRequiredService<IBookingService>();
                    await bookings.ApplySeatResultAsync(result, cancellationToken);
                }

                consumer.Commit(record);
            }
        }
        finally
        {
            consumer.Close();
        }
    }
}
