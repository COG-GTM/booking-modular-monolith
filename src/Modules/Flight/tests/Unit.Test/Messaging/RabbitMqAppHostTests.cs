using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using FluentAssertions;
using Xunit;

namespace Unit.Test.Messaging;

public class RabbitMqAppHostTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task should_persist_rabbitmq_data_in_run_and_publish_modes(bool publish)
    {
        string[] args = publish
            ? ["--operation", "publish", "--publisher", "docker-compose", "--output-path", Path.GetTempPath()]
            : [];
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(args);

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
        volume.Source.Should().Be("rabbitmq-data");
        volume.Type.Should().Be(ContainerMountType.Volume);
        volume.IsReadOnly.Should().BeFalse();
        lifetimes.Should().ContainSingle().Which.Lifetime.Should().Be(ContainerLifetime.Persistent);
        environment.EnvironmentVariables.Should().Contain("RABBITMQ_NODENAME", "rabbit@localhost");
    }
}
