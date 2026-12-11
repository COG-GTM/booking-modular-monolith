using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using FluentAssertions;
using Xunit;

namespace Unit.Test.Messaging;

public class RabbitMqAppHostTests
{
    [Theory]
    [InlineData(true, true, "rabbitmq-data")]
    [InlineData(true, false, "booking-services-rabbitmq-data")]
    [InlineData(false, true, "rabbitmq-data")]
    [InlineData(false, false, "booking-services-rabbitmq-data")]
    public async Task should_persist_rabbitmq_data_in_a_topology_specific_volume(
        bool publish,
        bool useMonolith,
        string volumeName
    )
    {
        string[] args = publish
            ? ["--operation", "publish", "--publisher", "docker-compose", "--output-path", Path.GetTempPath()]
            : [];
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(
            [.. args, "--Topology:UseMonolith", useMonolith.ToString()]
        );

        var rabbitmq = builder.Resources.OfType<RabbitMQServerResource>().Should().ContainSingle().Subject;
        var dataMounts = rabbitmq
            .Annotations.OfType<ContainerMountAnnotation>()
            .Where(mount => mount.Target == "/var/lib/rabbitmq");
        var lifetimes = rabbitmq.Annotations.OfType<ContainerLifetimeAnnotation>();
        var environment = new EnvironmentCallbackContext(builder.ExecutionContext, rabbitmq);
        foreach (var annotation in rabbitmq.Annotations.OfType<EnvironmentCallbackAnnotation>().ToArray())
        {
            await annotation.Callback(environment);
        }

        var volume = dataMounts.Should().ContainSingle().Subject;
        volume.Source.Should().Be(volumeName);
        volume.Type.Should().Be(ContainerMountType.Volume);
        volume.IsReadOnly.Should().BeFalse();
        lifetimes.Should().ContainSingle().Which.Lifetime.Should().Be(ContainerLifetime.Persistent);
        environment.EnvironmentVariables.Should().Contain("RABBITMQ_NODENAME", "rabbit@localhost");
    }
}
