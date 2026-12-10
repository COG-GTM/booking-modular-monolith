namespace BuildingBlocks.EFCore;

public class PostgresOptions
{
    public string? ConnectionString { get; set; }
    public Dictionary<string, string> ConnectionStrings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Schemas { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
