namespace BuildingBlocks.PersistMessageProcessor;

public class PersistMessageOptions
{
    public int? Interval { get; set; } = 30;
    public bool Enabled { get; set; } = true;
    public string? ConnectionString { get; set; }
    public Dictionary<string, string> ConnectionStrings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PersistMessageModuleOptions<TModule>(string moduleName)
{
    public string ModuleName { get; } = moduleName;
}
