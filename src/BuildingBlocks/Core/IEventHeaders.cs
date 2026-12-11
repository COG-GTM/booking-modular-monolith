namespace BuildingBlocks.Core;

public interface IEventHeaders
{
    IDictionary<string, object?> GetHeaders();
}
