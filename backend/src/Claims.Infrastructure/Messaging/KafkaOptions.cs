namespace Claims.Infrastructure.Messaging;

public sealed class KafkaOptions
{
    public const string SectionName = "Kafka";

    public string BootstrapServers { get; init; } = "localhost:9094";

    /// <summary>Single topic for claim lifecycle events, keyed by claim id so events for one claim stay ordered.</summary>
    public string ClaimsEventsTopic { get; init; } = "claims.events";

    public string NotificationsConsumerGroup { get; init; } = "claims-notifications";
}
