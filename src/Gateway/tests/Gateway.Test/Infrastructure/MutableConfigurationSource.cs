using Microsoft.Extensions.Configuration;

namespace Gateway.Test.Infrastructure;

// Simulates an operator editing gateway configuration at runtime (file/env/config-server reload).
public sealed class MutableConfigurationSource : IConfigurationSource
{
    public MutableConfigurationProvider Provider { get; } = new();

    public IConfigurationProvider Build(IConfigurationBuilder builder) => Provider;
}

public sealed class MutableConfigurationProvider : ConfigurationProvider
{
    public void SetAndReload(IReadOnlyDictionary<string, string?> values)
    {
        foreach (var (key, value) in values)
            Data[key] = value;

        OnReload();
    }
}
