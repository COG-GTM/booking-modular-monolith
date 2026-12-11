using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using FluentAssertions;
using Xunit;

namespace Unit.Test.Messaging;

public class ServiceTopologyAppHostTests
{
    [Theory]
    [InlineData(false, "booking-services-postgres-data", "booking-eventstore-data")]
    [InlineData(true, "postgres-data", "eventstore-data")]
    public async Task should_keep_write_and_read_stores_across_local_restarts(
        bool useMonolith,
        string postgresVolume,
        string eventStoreVolume
    )
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(
            ["--Topology:UseMonolith", useMonolith.ToString()]
        );

        AssertDataVolume(builder.Resources.Single(resource => resource.Name == "postgres"), postgresVolume);
        AssertDataVolume(builder.Resources.Single(resource => resource.Name == "mongo"), "mongo-data");
        AssertDataVolume(builder.Resources.Single(resource => resource.Name == "eventstore"), eventStoreVolume);
    }

    [Fact]
    public async Task should_wait_for_passenger_before_starting_identity()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>();

        var identity = builder.Resources.Single(resource => resource.Name == "identity");
        var passenger = builder.Resources.Single(resource => resource.Name == "passenger");
        identity.Annotations.OfType<WaitAnnotation>().Should().Contain(wait => wait.Resource == passenger);
        passenger.Annotations.OfType<WaitAnnotation>().Should().NotContain(wait => wait.Resource == identity);
    }

    [Fact]
    public async Task should_probe_standalone_identity_readiness()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>();

        var identity = builder.Resources.Single(resource => resource.Name == "identity");
        var probe = Assert.Single(identity.Annotations.OfType<HealthCheckAnnotation>());
        Assert.Contains("_/health/ready_", probe.Key, StringComparison.Ordinal);
    }

    [Fact]
    public async Task should_wait_for_all_split_destinations_before_starting_gateway()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>();

        var gateway = builder.Resources.Single(resource => resource.Name == "gateway");
        gateway
            .Annotations.OfType<WaitAnnotation>()
            .Select(wait => wait.Resource.Name)
            .Should()
            .BeEquivalentTo(new[] { "identity", "flight", "passenger", "booking" });
    }

    private static void AssertDataVolume(IResource resource, string volume)
    {
        resource.Annotations.OfType<ContainerMountAnnotation>().Should().Contain(mount => mount.Source == volume);
        resource
            .Annotations.OfType<ContainerLifetimeAnnotation>()
            .Should()
            .ContainSingle()
            .Which.Lifetime.Should()
            .Be(ContainerLifetime.Persistent);
    }
}
