namespace Practicum.Bookings.Infrastructure.Messaging;

public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    public string BootstrapServers { get; set; } = "";
    public string ConsumerGroup { get; set; } = "practicum-bookings";
}
