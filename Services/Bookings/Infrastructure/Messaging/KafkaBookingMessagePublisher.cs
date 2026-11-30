using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Practicum.Bookings.Application.Interfaces;
using Practicum.Contracts;

namespace Practicum.Bookings.Infrastructure.Messaging;

public sealed class KafkaBookingMessagePublisher(IOptions<KafkaOptions> options)
    : IBookingMessagePublisher, IDisposable
{
    private readonly IProducer<string, string> _producer = new ProducerBuilder<string, string>(new ProducerConfig
    {
        BootstrapServers = options.Value.BootstrapServers,
        EnableIdempotence = true,
        Partitioner = Partitioner.Murmur2Random,
        MessageTimeoutMs = 10_000
    }).Build();

    public Task PublishAsync(BookingConfirmed confirmation, CancellationToken cancellationToken) =>
        PublishAsync(KafkaTopics.BookingConfirmed, confirmation.EventId, confirmation, cancellationToken);

    public Task PublishAsync(BookingSeatCommand command, CancellationToken cancellationToken) =>
        PublishAsync(KafkaTopics.BookingSeatCommands, command.EventId, command, cancellationToken);

    private async Task PublishAsync<T>(string topic, Guid eventId, T message, CancellationToken cancellationToken)
    {
        await _producer.ProduceAsync(topic, new Message<string, string>
        {
            Key = eventId.ToString("D"),
            Value = JsonSerializer.Serialize(message, JsonSerializerOptions.Web)
        }, cancellationToken);
    }

    public void Dispose()
    {
        try
        {
            _producer.Flush(TimeSpan.FromSeconds(5));
        }
        finally
        {
            _producer.Dispose();
        }
    }
}
