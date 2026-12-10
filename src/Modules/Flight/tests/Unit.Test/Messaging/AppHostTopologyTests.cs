using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Xunit;

namespace Unit.Test.Messaging;

public class AppHostTopologyTests
{
    [Theory]
    [InlineData(false, "127.0.0.1")]
    [InlineData(true, "0.0.0.0")]
    public async Task default_topology_routes_to_standalone_hosts_with_isolated_dependencies(
        bool publish,
        string bindAddress
    )
    {
        var builder = await CreateTopologyAsync(publish: publish);
        var projects = builder.Resources.OfType<ProjectResource>().ToDictionary(resource => resource.Name);
        Assert.Equal(["booking", "flight", "gateway", "identity", "passenger"], projects.Keys.Order());

        var gateway = projects["gateway"];
        var gatewayEnvironment = await GetEnvironmentAsync(builder, gateway);
        Assert.True(new EndpointReference(gateway, "http").EndpointAnnotation.IsExternal);
        Assert.Equal("false", gatewayEnvironment["Gateway__EnableMonolithFallback"]);
        AssertRoute("identity", "identity-oidc", "identity-discovery", "identity-api");
        AssertRoute("flight", "flight-api");
        AssertRoute("passenger", "passenger-api");
        AssertRoute("booking", "booking-api");

        await AssertModuleAsync("identity", "Identity", "identity", "identity-db", "identity_service", "passenger");
        await AssertModuleAsync("flight", "Flight", "flight", "flight-db", "flight_service", "mongo");
        await AssertModuleAsync("passenger", "Passenger", "passenger", "passenger-db", "passenger_service", "mongo");
        var bookingEnvironment = await AssertModuleAsync(
            "booking",
            "Booking",
            "booking-persist-message",
            "booking-outbox-db",
            "booking_service_outbox",
            "mongo",
            "eventstore",
            "flight",
            "passenger"
        );
        foreach (var name in new[] { "flight", "passenger" })
        {
            var key = $"Grpc__{char.ToUpperInvariant(name[0])}{name[1..]}Address";
            Assert.Equal($"http://_grpc.{name}", bookingEnvironment[key]);
            AssertEndpoint(bookingEnvironment, $"services__{name}__grpc__0", projects[name], "grpc");
            var environment = await GetEnvironmentAsync(builder, projects[name]);
            foreach (var (kind, endpoint) in new[] { ("Http", "http"), ("Grpc", "grpc") })
            {
                var targetPort = new EndpointReference(projects[name], endpoint).Property(EndpointProperty.TargetPort);
                Assert.Equal(
                    $"http://{bindAddress}:{targetPort.ValueExpression}",
                    Assert.IsType<ReferenceExpression>(environment[$"Kestrel__Endpoints__{kind}__Url"]).ValueExpression
                );
            }
        }

        var identityEndpoint = new EndpointReference(projects["identity"], "http")
            .Property(EndpointProperty.Url)
            .ValueExpression;
        foreach (var project in projects.Values)
        {
            var environment = await GetEnvironmentAsync(builder, project);
            AssertEndpoint(environment, "Jwt__Authority", gateway, "http");
            Assert.Equal(
                $"{identityEndpoint}/.well-known/openid-configuration",
                Assert.IsType<ReferenceExpression>(environment["Jwt__MetadataAddress"]).ValueExpression
            );
            Assert.Equal("true", environment["ObservabilityOptions__UseOTLPExporter"]);
            if (publish)
            {
                Assert.DoesNotContain("ObservabilityOptions__UseAspireOTLPExporter", environment.Keys);
            }
            else
            {
                Assert.Equal("true", environment["ObservabilityOptions__UseAspireOTLPExporter"]);
                Assert.Equal(
                    "http://localhost:4319",
                    environment["ObservabilityOptions__AspireDashboardOTLPOptions__OTLPGrpcExporterEndpoint"]
                );
            }
        }

        void AssertRoute(string destination, params string[] routes)
        {
            AssertEndpoint(
                gatewayEnvironment,
                $"ReverseProxy__Clusters__{destination}__Destinations__primary__Address",
                projects[destination],
                "http"
            );
            foreach (var route in routes)
            {
                Assert.Equal(destination, gatewayEnvironment[$"ReverseProxy__Routes__{route}__ClusterId"]);
            }
        }

        async Task<Dictionary<string, object>> AssertModuleAsync(
            string name,
            string module,
            string connectionName,
            string databaseResource,
            string databaseName,
            params string[] dependencies
        )
        {
            var project = projects[name];
            var environment = await GetEnvironmentAsync(builder, project);
            var database = AssertConnection(environment, connectionName, databaseResource);
            Assert.Equal(databaseName, Assert.IsType<PostgresDatabaseResource>(database).DatabaseName);
            AssertConnection(environment, "rabbitmq", "rabbitmq");
            Assert.Equal("RabbitMq", environment["MassTransitOptions__Transport"]);
            Assert.Equal("true", environment[$"Modules__{module}__BackgroundProcessingEnabled"]);
            Assert.Equal(
                dependencies.Concat([databaseResource, "postgres", "rabbitmq"]).Order(),
                project.Annotations.OfType<WaitAnnotation>().Select(wait => wait.Resource.Name).Order()
            );
            Assert.Equal(
                dependencies
                    .Where(name => name is "mongo" or "eventstore")
                    .Concat([connectionName, "rabbitmq"])
                    .Order(),
                environment.Keys.Where(key => key.StartsWith("ConnectionStrings__")).Select(key => key[19..]).Order()
            );
            return environment;
        }
    }

    [Fact]
    public async Task monolith_topology_uses_api_and_legacy_database_aliases_instead_of_standalone_hosts()
    {
        var builder = await CreateTopologyAsync(useMonolith: true);
        var projects = builder.Resources.OfType<ProjectResource>().ToDictionary(resource => resource.Name);
        Assert.Equal(["api", "gateway"], projects.Keys.Order());

        var api = projects["api"];
        var apiEnvironment = await GetEnvironmentAsync(builder, api);
        foreach (
            var (alias, resource) in new[]
            {
                ("booking-persist-message", "booking-outbox-db"),
                ("flight", "flight-db"),
                ("identity", "identity-db"),
                ("passenger", "passenger-db"),
            }
        )
        {
            var database = AssertConnection(apiEnvironment, alias, resource);
            Assert.Equal(alias, Assert.IsType<PostgresDatabaseResource>(database).DatabaseName);
        }
        AssertEndpoint(apiEnvironment, "Services__flight__https__0", api, "https");
        AssertEndpoint(apiEnvironment, "Services__passenger__https__0", api, "https");

        var gateway = projects["gateway"];
        var gatewayEnvironment = await GetEnvironmentAsync(builder, gateway);
        AssertEndpoint(
            gatewayEnvironment,
            "ReverseProxy__Clusters__monolith__Destinations__primary__Address",
            api,
            "http"
        );
        Assert.DoesNotContain("Gateway__EnableMonolithFallback", gatewayEnvironment.Keys);
        Assert.Same(api, Assert.Single(gateway.Annotations.OfType<WaitAnnotation>()).Resource);
    }

    private static Task<IDistributedApplicationTestingBuilder> CreateTopologyAsync(
        bool useMonolith = false,
        bool publish = false
    )
    {
        List<string> args = ["--ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL", "http://localhost:4319"];
        if (useMonolith)
        {
            args.AddRange(["--Topology:UseMonolith", "true"]);
        }
        if (publish)
        {
            args.AddRange(
                ["--operation", "publish", "--publisher", "docker-compose", "--output-path", Path.GetTempPath()]
            );
        }
        return DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>([.. args]);
    }

    private static async Task<Dictionary<string, object>> GetEnvironmentAsync(
        IDistributedApplicationTestingBuilder builder,
        IResource resource
    )
    {
        var context = new EnvironmentCallbackContext(builder.ExecutionContext, resource);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }
        return context.EnvironmentVariables;
    }

    private static void AssertEndpoint(
        Dictionary<string, object> environment,
        string key,
        IResource resource,
        string name
    )
    {
        var reference = Assert.IsType<EndpointReference>(environment[key]);
        Assert.Same(resource, reference.Resource);
        Assert.Equal(name, reference.EndpointName);
    }

    private static IResource AssertConnection(Dictionary<string, object> environment, string alias, string resourceName)
    {
        var reference = Assert.IsType<ConnectionStringReference>(environment[$"ConnectionStrings__{alias}"]);
        Assert.Equal(resourceName, reference.Resource.Name);
        return reference.Resource;
    }
}
