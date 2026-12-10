namespace BuildingBlocks.Mongo;

public class MongoOptions
{
    public string ConnectionString { get; set; } = null!;
    public string DatabaseName { get; set; } = null!;
    public Dictionary<string, MongoServiceOptions> Services { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public static Guid UniqueId { get; set; } = Guid.NewGuid();
}

public class MongoServiceOptions
{
    public string? ConnectionString { get; set; }
    public string? DatabaseName { get; set; }
}
