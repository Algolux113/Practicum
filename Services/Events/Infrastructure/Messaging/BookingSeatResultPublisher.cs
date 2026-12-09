using System.Text.Json;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Practicum.Contracts;
using Practicum.Events.Infrastructure.DataAccess;

namespace Practicum.Events.Infrastructure.Messaging;

internal sealed class BookingSeatResultPublisher(
    IServiceScopeFactory scopeFactory,
    IOptions<KafkaOptions> options,
    ILogger<BookingSeatResultPublisher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig
        {
            BootstrapServers = options.Value.BootstrapServers,
            EnableIdempotence = true,
            Partitioner = Partitioner.Murmur2Random,
            MessageTimeoutMs = 10_000
        }).Build();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var context = scope.ServiceProvider.GetRequiredService<EventsDbContext>();
                    var pending = await context.PendingSeatResults.AsNoTracking().OrderBy(item => item.BookingId)
                        .Take(100).ToListAsync(stoppingToken);
                    foreach (var item in pending)
                    {
                        var result = new BookingSeatResult(item.BookingId, item.EventId, item.Reserved, item.Completed);
                        await producer.ProduceAsync(KafkaTopics.BookingSeatResults, new Message<string, string>
                        {
                            Key = item.EventId.ToString("D"),
                            Value = JsonSerializer.Serialize(result, JsonSerializerOptions.Web)
                        }, stoppingToken);
                        await context.PendingSeatResults.Where(row => row.BookingId == item.BookingId)
                            .ExecuteDeleteAsync(stoppingToken);
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Отправка результатов резервирования будет повторена.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Неотправленные результаты остаются в outbox.
        }
    }
}
