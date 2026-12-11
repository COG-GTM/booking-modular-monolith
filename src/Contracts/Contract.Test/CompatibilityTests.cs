using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Core.Event;
using Google.Protobuf.Reflection;
using Xunit;

namespace Booking.Contracts.Test;

public class CompatibilityTests
{
    private static readonly JsonSerializerOptions OutboxJson = JsonSerializerOptions.Default;

    [Fact]
    public void PublishedMessagesPreserveTheirContract()
    {
        var messages = typeof(IIntegrationEvent)
            .Assembly.GetExportedTypes()
            .Where(type => !type.IsAbstract && typeof(IIntegrationEvent).IsAssignableFrom(type));
        var deployed = ReadBaseline("messages.baseline");
        var properties = messages.SelectMany(DescribeMessageProperties).ToArray();
        var current = messages
            .Select(type => $"event {type.FullName}")
            .Concat(properties.Select(property => property.Entry));
        var problems = MissingEntries(
                deployed.Where(entry => !entry.StartsWith("required ", StringComparison.Ordinal)),
                current
            )
            .Concat(NewRequiredEntries(deployed, properties));
        AssertNoProblems("messages.baseline", problems);
    }

    [Fact]
    public void OutboxPropertyRenamesThatOnlyChangeCaseAreDetected()
    {
        var deployed = $"property {typeof(CaseChangedUserCreated).FullName}.PassportNumber System.String NotNull";
        Assert.Equal(
            new[] { deployed },
            MissingEntries(
                [deployed],
                DescribeMessageProperties(typeof(CaseChangedUserCreated)).Select(property => property.Entry)
            )
        );
    }

    [Theory]
    [InlineData(nameof(NullableUserCreated.Name))]
    [InlineData(nameof(NullableUserCreated.PassportNumber))]
    public void OutboxPropertiesThatBecomeNullableAreDetected(string member)
    {
        var type = typeof(NullableUserCreated);
        var deployed = $"property {type.FullName}.{member} System.String NotNull";
        var current = DescribeMessageProperties(type).Select(property => property.Entry).ToArray();

        Assert.Contains($"property {type.FullName}.{member} System.String Nullable", current);
        Assert.Equal(new[] { deployed }, MissingEntries([deployed], current));
    }

    [Theory]
    [InlineData(typeof(WithJsonRequired), nameof(WithJsonRequired.PassportNumber))]
    [InlineData(typeof(WithRequiredProperty), nameof(WithRequiredProperty.PassportNumber))]
    [InlineData(typeof(WithRequiredParameter), nameof(WithRequiredParameter.PassportNumber))]
    public void AddedRequiredOutboxPropertiesAreDetected(Type type, string member)
    {
        var deployed = new[] { $"event {type.FullName}", $"required {type.FullName}.Name System.String" };
        Assert.Equal(
            new[] { $"required {type.FullName}.{member} System.String" },
            NewRequiredEntries(deployed, DescribeMessageProperties(type))
        );
    }

    [Fact]
    public void AddedOptionalOutboxPropertiesAndNewEventsAreCompatible()
    {
        var type = typeof(WithOptionalParameter);
        var deployed = new[] { $"event {type.FullName}", $"required {type.FullName}.Name System.String" };
        var properties = DescribeMessageProperties(type)
            .Concat(DescribeMessageProperties(typeof(WithRequiredParameter)));
        Assert.Empty(NewRequiredEntries(deployed, properties));
    }

    [Fact]
    public void GeneratedGrpcDescriptorsPreserveTheirContract()
    {
        var files = typeof(global::Flight.FlightReflection)
            .Assembly.GetTypes()
            .Select(type => type.GetProperty("Descriptor", BindingFlags.Public | BindingFlags.Static))
            .Where(property => property?.PropertyType == typeof(FileDescriptor))
            .Select(property => (FileDescriptor)property!.GetValue(null)!);

        AssertNoProblems(
            "grpc.baseline",
            MissingEntries(ReadBaseline("grpc.baseline"), files.SelectMany(DescribeFile))
        );
    }

    [Theory]
    [InlineData(
        "property contracts.UserCreated.PassportNumber System.String NotNull",
        "property contracts.UserCreated.PassportNumber System.Int32 NotNull"
    )]
    [InlineData("field flight.Request.id 1 String Optional - -", "field flight.Request.id 2 String Optional - -")]
    [InlineData("field flight.Request.id 1 String Optional - -", "field flight.Request.id 1 Int32 Optional - -")]
    [InlineData(
        "rpc flight.FlightService.GetById flight.Request flight.Response False False",
        "rpc flight.FlightService.FetchById flight.Request flight.Response False False"
    )]
    public void IncompatibleChangesAreDetected(string deployed, string replacement)
    {
        Assert.Equal(new[] { deployed }, MissingEntries([deployed], [replacement]));
    }

    [Fact]
    public void AdditiveChangesAreCompatible()
    {
        const string deployed = "field flight.Request.id 1 String Optional - -";
        Assert.Empty(MissingEntries([deployed], [deployed, "field flight.Request.extra 2 String Optional - -"]));
    }

    private static string[] ReadBaseline(string baseline) =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, baseline));

    private static void AssertNoProblems(string baseline, IEnumerable<string> entries)
    {
        var problems = entries.ToArray();
        Assert.True(problems.Length == 0, $"Incompatible entries in {baseline}:\n{string.Join('\n', problems)}");
    }

    private static string[] MissingEntries(IEnumerable<string> baseline, IEnumerable<string> current) =>
        baseline.Except(current, StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> NewRequiredEntries(
        IEnumerable<string> deployed,
        IEnumerable<MessageProperty> properties
    )
    {
        var baseline = deployed.ToHashSet(StringComparer.Ordinal);
        return properties
            .Where(property => property.IsRequired && baseline.Contains($"event {property.EventName}"))
            .Select(property => property.RequiredEntry)
            .Where(entry => !baseline.Contains(entry));
    }

    private static IEnumerable<MessageProperty> DescribeMessageProperties(Type type)
    {
        var nullability = new NullabilityInfoContext();
        return OutboxJson
            .GetTypeInfo(type)
            .Properties.Where(property =>
                property.Get is not null && (property.Set is not null || property.AssociatedParameter is not null)
            )
            .Select(property => new MessageProperty(
                type.FullName!,
                property.Name,
                property.PropertyType,
                property.AttributeProvider switch
                {
                    PropertyInfo member => nullability.Create(member).ReadState,
                    FieldInfo member => nullability.Create(member).ReadState,
                    _ => NullabilityState.Unknown,
                },
                property.IsRequired || property.AssociatedParameter is { HasDefaultValue: false, IsNullable: false }
            ));
    }

    private sealed record MessageProperty(
        string EventName,
        string Name,
        Type Type,
        NullabilityState Nullability,
        bool IsRequired
    )
    {
        public string Entry => $"property {EventName}.{Name} {Type.FullName} {Nullability}";
        public string RequiredEntry => $"required {EventName}.{Name} {Type.FullName}";
    }

    private sealed record CaseChangedUserCreated(string passportNumber);

    private sealed record NullableUserCreated(string? Name = null, string? PassportNumber = null);

    private sealed record WithJsonRequired(string Name, [property: JsonRequired] string? PassportNumber = null);

    private sealed record WithRequiredProperty(string Name)
    {
        public required string PassportNumber { get; init; }
    }

    private sealed record WithRequiredParameter(string Name, string PassportNumber);

    private sealed record WithOptionalParameter(string Name, string PassportNumber = "");

    private static IEnumerable<string> DescribeFile(FileDescriptor file) =>
        file
            .MessageTypes.SelectMany(DescribeMessage)
            .Concat(file.EnumTypes.SelectMany(DescribeEnum))
            .Concat(
                file.Services.SelectMany(service =>
                    service
                        .Methods.Select(method =>
                            $"rpc {method.FullName} {method.InputType.FullName} {method.OutputType.FullName} {method.IsClientStreaming} {method.IsServerStreaming}"
                        )
                        .Prepend($"service {service.FullName}")
                )
            );

    private static IEnumerable<string> DescribeMessage(MessageDescriptor message) =>
        message
            .Fields.InFieldNumberOrder()
            .Select(field =>
            {
                var proto = field.ToProto();
                var type = proto.HasTypeName ? proto.TypeName : "-";
                var oneof = field.ContainingOneof?.Name ?? "-";
                return $"field {field.FullName} {field.FieldNumber} {field.FieldType} {proto.Label} {type} {oneof}";
            })
            .Prepend($"message {message.FullName}")
            .Concat(message.NestedTypes.SelectMany(DescribeMessage))
            .Concat(message.EnumTypes.SelectMany(DescribeEnum));

    private static IEnumerable<string> DescribeEnum(EnumDescriptor @enum) =>
        @enum.Values.Select(value => $"enum-value {value.FullName} {value.Number}").Prepend($"enum {@enum.FullName}");
}
