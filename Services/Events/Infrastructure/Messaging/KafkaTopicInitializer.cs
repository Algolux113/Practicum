using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Practicum.Contracts;

namespace Practicum.Events.Infrastructure.Messaging;

internal sealed class KafkaTopicInitializer(
    IOptions<KafkaOptions> options,
    ILogger<KafkaTopicInitializer> logger) : IHostedService
{
    private bool _created;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await EnsureCreatedAsync(cancellationToken);
            _created = true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Не удалось создать топик {Topic} при запуске. Подписчик повторит попытку.",
                KafkaTopics.BookingConfirmed);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task RetryUntilCreatedAsync(CancellationToken cancellationToken)
    {
        while (!_created && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                await EnsureCreatedAsync(cancellationToken);
                _created = true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Не удалось создать топик {Topic}. Попытка будет повторена.",
                    KafkaTopics.BookingConfirmed);
            }
        }
    }

    private async Task EnsureCreatedAsync(CancellationToken cancellationToken)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig
        {
            BootstrapServers = options.Value.BootstrapServers
        }).Build();

        try
        {
            string[] topics = [KafkaTopics.BookingConfirmed, KafkaTopics.BookingSeatCommands, KafkaTopics.BookingSeatResults];
            await admin.CreateTopicsAsync(
                topics.Select(topic => new TopicSpecification
                {
                    Name = topic,
                    NumPartitions = 3,
                    ReplicationFactor = 1
                }),
                new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(5) })
                .WaitAsync(cancellationToken);
        }
        catch (CreateTopicsException ex) when (ex.Results.All(result =>
            result.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
            // Другой экземпляр мог создать топик первым.
        }
    }
}
