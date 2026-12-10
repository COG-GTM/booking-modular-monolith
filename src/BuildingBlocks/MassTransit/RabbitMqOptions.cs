namespace BuildingBlocks.MassTransit;

public class RabbitMqOptions
{
    public string HostName { get; set; }
    public string ExchangeName { get; set; }
    public string UserName { get; set; }
    public string Password { get; set; }
    public ushort? Port { get; set; }
    public string VirtualHost { get; set; } = "/";

    public Uri GetAmqpUri()
    {
        var virtualHost = string.IsNullOrEmpty(VirtualHost) || VirtualHost == "/" ? string.Empty : Uri.EscapeDataString(VirtualHost);

        return new UriBuilder("amqp", HostName, Port ?? 5672, virtualHost)
        {
            UserName = Uri.EscapeDataString(UserName ?? string.Empty),
            Password = Uri.EscapeDataString(Password ?? string.Empty),
        }.Uri;
    }
}
