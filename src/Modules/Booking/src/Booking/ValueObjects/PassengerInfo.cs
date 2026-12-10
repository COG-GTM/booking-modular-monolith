using MongoDB.Bson.Serialization.Attributes;
using Newtonsoft.Json;

namespace Booking.Booking.ValueObjects;

using Exceptions;

public record PassengerInfo
{
    [BsonElement]
    public string Name { get; }

    [BsonConstructor]
    [JsonConstructor]
    private PassengerInfo(string name)
    {
        Name = name;
    }

    public static PassengerInfo Of(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidPassengerNameException(name);
        }

        return new PassengerInfo(name);
    }
}
