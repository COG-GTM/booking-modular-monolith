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
    public async Task should_persist_rabbitmq_data_only_in_publish_mode(bool publish)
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

        if (publish)
        {
            var volume = dataMounts.Should().ContainSingle().Subject;
            volume.Source.Should().Be("rabbitmq-data");
            volume.Type.Should().Be(ContainerMountType.Volume);
            volume.IsReadOnly.Should().BeFalse();
            lifetimes.Should().ContainSingle().Which.Lifetime.Should().Be(ContainerLifetime.Persistent);
        }
        else
        {
            dataMounts.Should().BeEmpty();
            lifetimes.Should().NotContain(annotation => annotation.Lifetime == ContainerLifetime.Persistent);
        }
    }
}
