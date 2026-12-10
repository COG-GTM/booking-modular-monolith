namespace BuildingBlocks.MassTransit;

public class MassTransitOptions
{
    public TransportType Transport { get; set; } = TransportType.RabbitMq;
}
