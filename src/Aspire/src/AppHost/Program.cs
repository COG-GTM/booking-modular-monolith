using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Projects;

var builder = DistributedApplication.CreateBuilder(args);
var useMonolith = builder.Configuration.GetValue<bool>("Topology:UseMonolith");

builder.AddDockerComposeEnvironment("docker-compose");

// 1. Database Services
var pgUsername = builder.AddParameter("pg-username", "postgres", secret: true);
var pgPassword = builder.AddParameter("pg-password", "postgres", secret: true);

var postgres = builder
    .AddPostgres("postgres", pgUsername, pgPassword)
    .WithImageTag("16")
    .WithEndpoint(
        "tcp",
        e =>
        {
            e.Port = 5432;
            e.TargetPort = 5432;
            e.IsProxied = true;
            e.IsExternal = false;
        }
    )
    .WithArgs("-c", "wal_level=logical", "-c", "max_prepared_transactions=10")
    .WithDataVolume(useMonolith ? "postgres-data" : "booking-services-postgres-data")
    .WithLifetime(ContainerLifetime.Persistent);

var flightDb = postgres.AddDatabase("flight-db", useMonolith ? "flight" : "flight_service");
var passengerDb = postgres.AddDatabase("passenger-db", useMonolith ? "passenger" : "passenger_service");
var identityDb = postgres.AddDatabase("identity-db", useMonolith ? "identity" : "identity_service");
var bookingPersistMessageDb = postgres.AddDatabase(
    "booking-outbox-db",
    useMonolith ? "booking-persist-message" : "booking_service_outbox"
);

var mongoUsername = builder.AddParameter("mongo-username", "root", secret: true);
var mongoPassword = builder.AddParameter("mongo-password", "secret", secret: true);

var mongo = builder
    .AddMongoDB("mongo", userName: mongoUsername, password: mongoPassword)
    .WithImage("mongo")
    .WithImageTag("latest")
    .WithEndpoint(
        "tcp",
        e =>
        {
            e.Port = 27017;
            e.TargetPort = 27017;
            e.IsProxied = true;
            e.IsExternal = false;
        }
    )
    .WithDataVolume("mongo-data")
    .WithLifetime(ContainerLifetime.Persistent);

var redis = builder
    .AddRedis("redis")
    .WithImage("redis:latest")
    .WithEndpoint(
        "tcp",
        e =>
        {
            e.Port = 6379;
            e.TargetPort = 6379;
            e.IsProxied = true;
            e.IsExternal = false;
        }
    );

if (builder.ExecutionContext.IsPublishMode)
{
    redis.WithDataVolume("redis-data").WithLifetime(ContainerLifetime.Persistent);
}

var eventstore = builder
    .AddEventStore("eventstore")
    .WithImage("eventstore/eventstore")
    .WithEnvironment("EVENTSTORE_CLUSTER_SIZE", "1")
    .WithEnvironment("EVENTSTORE_RUN_PROJECTIONS", "All")
    .WithEnvironment("EVENTSTORE_START_STANDARD_PROJECTIONS", "True")
    .WithEnvironment("EVENTSTORE_INSECURE", "True")
    .WithEnvironment("EVENTSTORE_ENABLE_ATOM_PUB_OVER_HTTP", "True")
    .WithEndpoint(
        "http",
        e =>
        {
            e.TargetPort = 2113;
            e.Port = 2113;
            e.IsProxied = true;
            e.IsExternal = true;
        }
    )
    .WithEndpoint(port: 1113, targetPort: 1113, name: "tcp", isProxied: true, isExternal: false)
    .WithHttpHealthCheck("/health/live", statusCode: (int)HttpStatusCode.NoContent, endpointName: "http")
    .WithDataVolume(useMonolith ? "eventstore-data" : "booking-eventstore-data")
    .WithLifetime(ContainerLifetime.Persistent);

// 2. Messaging Services
var rabbitmqUsername = builder.AddParameter("rabbitmq-username", "guest", secret: true);
var rabbitmqPassword = builder.AddParameter("rabbitmq-password", "guest", secret: true);

var rabbitmq = builder
    .AddRabbitMQ("rabbitmq", rabbitmqUsername, rabbitmqPassword)
    .WithManagementPlugin()
    .WithEndpoint(
        "tcp",
        e =>
        {
            e.TargetPort = 5672;
            e.Port = 5672;
            e.IsProxied = true;
            e.IsExternal = false;
        }
    )
    .WithEndpoint(
        "management",
        e =>
        {
            e.TargetPort = 15672;
            e.Port = 15672;
            e.IsProxied = true;
            e.IsExternal = true;
        }
    );

if (builder.ExecutionContext.IsPublishMode)
{
    // The data directory is keyed by node name; pin it so a recreated container reopens the same store.
    rabbitmq
        .WithDataVolume("rabbitmq-data")
        .WithEnvironment("RABBITMQ_NODENAME", "rabbit@localhost")
        .WithLifetime(ContainerLifetime.Persistent);
}

// // 3. Observability Services
var jaeger = builder
    .AddContainer("jaeger-all-in-one", "jaegertracing/all-in-one")
    .WithEndpoint(
        port: 6831,
        targetPort: 6831,
        name: "agent",
        protocol: ProtocolType.Udp,
        isProxied: true,
        isExternal: false
    )
    .WithEndpoint(port: 16686, targetPort: 16686, name: "http", isProxied: true, isExternal: true)
    .WithEndpoint(port: 14268, targetPort: 14268, name: "collector", isProxied: true, isExternal: false)
    .WithEndpoint(port: 14317, targetPort: 4317, name: "otlp-grpc", isProxied: true, isExternal: false)
    .WithEndpoint(port: 14318, targetPort: 4318, name: "otlp-http", isProxied: true, isExternal: false);

if (builder.ExecutionContext.IsPublishMode)
{
    jaeger.WithLifetime(ContainerLifetime.Persistent);
}

var zipkin = builder
    .AddContainer("zipkin-all-in-one", "openzipkin/zipkin")
    .WithEndpoint(port: 9411, targetPort: 9411, name: "http", isProxied: true, isExternal: true);

if (builder.ExecutionContext.IsPublishMode)
{
    zipkin.WithLifetime(ContainerLifetime.Persistent);
}

var otelCollector = builder
    .AddContainer("otel-collector", "otel/opentelemetry-collector-contrib")
    .WithBindMount(
        "../../../../deployments/configs/otel-collector-config.yaml",
        "/etc/otelcol-contrib/config.yaml",
        isReadOnly: true
    )
    .WithArgs("--config=/etc/otelcol-contrib/config.yaml")
    .WithEndpoint(port: 11888, targetPort: 1888, name: "otel-pprof", isProxied: true, isExternal: true)
    .WithEndpoint(port: 8888, targetPort: 8888, name: "otel-metrics", isProxied: true, isExternal: true)
    .WithEndpoint(port: 8889, targetPort: 8889, name: "otel-exporter-metrics", isProxied: true, isExternal: true)
    .WithEndpoint(port: 13133, targetPort: 13133, name: "otel-health", isProxied: true, isExternal: true)
    .WithEndpoint(port: 4317, targetPort: 4317, name: "otel-grpc", isProxied: true, isExternal: true)
    .WithEndpoint(port: 4318, targetPort: 4318, name: "otel-http", isProxied: true, isExternal: true)
    .WithEndpoint(port: 55679, targetPort: 55679, name: "otel-zpages", isProxied: true, isExternal: true);

if (builder.ExecutionContext.IsPublishMode)
{
    otelCollector.WithLifetime(ContainerLifetime.Persistent);
}

var prometheus = builder
    .AddContainer("prometheus", "prom/prometheus")
    .WithBindMount("../../../../deployments/configs/prometheus.yaml", "/etc/prometheus/prometheus.yml")
    .WithArgs(
        "--config.file=/etc/prometheus/prometheus.yml",
        "--storage.tsdb.path=/prometheus",
        "--web.console.libraries=/usr/share/prometheus/console_libraries",
        "--web.console.templates=/usr/share/prometheus/consoles",
        "--web.enable-remote-write-receiver"
    )
    .WithEndpoint(port: 9090, targetPort: 9090, name: "http", isProxied: true, isExternal: true);

if (builder.ExecutionContext.IsPublishMode)
{
    prometheus.WithLifetime(ContainerLifetime.Persistent);
}

var grafana = builder
    .AddContainer("grafana", "grafana/grafana")
    .WithEnvironment("GF_INSTALL_PLUGINS", "grafana-clock-panel,grafana-simple-json-datasource")
    .WithEnvironment("GF_SECURITY_ADMIN_USER", "admin")
    .WithEnvironment("GF_SECURITY_ADMIN_PASSWORD", "admin")
    .WithEnvironment("GF_FEATURE_TOGGLES_ENABLE", "traceqlEditor")
    .WithBindMount("../../../../deployments/configs/grafana/provisioning", "/etc/grafana/provisioning")
    .WithBindMount("../../../../deployments/configs/grafana/dashboards", "/var/lib/grafana/dashboards")
    .WithEndpoint(port: useMonolith ? 3002 : 3000, targetPort: 3000, name: "http", isProxied: true, isExternal: true);

if (builder.ExecutionContext.IsPublishMode)
{
    grafana.WithLifetime(ContainerLifetime.Persistent);
}

var nodeExporter = builder
    .AddContainer("node-exporter", "prom/node-exporter")
    .WithBindMount("/proc", "/host/proc", isReadOnly: true)
    .WithBindMount("/sys", "/host/sys", isReadOnly: true)
    .WithBindMount("/", "/rootfs", isReadOnly: true)
    .WithArgs("--path.procfs=/host/proc", "--path.rootfs=/rootfs", "--path.sysfs=/host/sys")
    .WithEndpoint(port: 9101, targetPort: 9100, name: "http", isProxied: true, isExternal: true);

if (builder.ExecutionContext.IsPublishMode)
{
    nodeExporter.WithLifetime(ContainerLifetime.Persistent);
}

var tempo = builder
    .AddContainer("tempo", "grafana/tempo", "2.7.2")
    .WithBindMount("../../../../deployments/configs/tempo.yaml", "/etc/tempo.yaml", isReadOnly: true)
    .WithArgs("--config.file=/etc/tempo.yaml")
    .WithEndpoint(port: 3200, targetPort: 3200, name: "http", isProxied: true, isExternal: false)
    .WithEndpoint(port: 9095, targetPort: 9095, name: "grpc", isProxied: true, isExternal: false)
    .WithEndpoint(targetPort: 4317, name: "otlp-grpc", isProxied: true, isExternal: false)
    .WithEndpoint(targetPort: 4318, name: "otlp-http", isProxied: true, isExternal: false);

if (builder.ExecutionContext.IsPublishMode)
{
    tempo.WithLifetime(ContainerLifetime.Persistent);
}

var loki = builder
    .AddContainer("loki", "grafana/loki")
    .WithBindMount("../../../../deployments/configs/loki-config.yaml", "/etc/loki/local-config.yaml", isReadOnly: true)
    .WithArgs("-config.file=/etc/loki/local-config.yaml")
    .WithEndpoint(port: 3100, targetPort: 3100, name: "http", isProxied: true, isExternal: false)
    .WithEndpoint(port: 9096, targetPort: 9096, name: "grpc", isProxied: true, isExternal: false);

if (builder.ExecutionContext.IsPublishMode)
{
    loki.WithLifetime(ContainerLifetime.Persistent);
}

var elasticsearch = builder
    .AddElasticsearch("elasticsearch")
    .WithImage("elasticsearch/elasticsearch", "8.17.0")
    .WithImageRegistry("docker.elastic.co")
    .WithEnvironment("discovery.type", "single-node")
    .WithEnvironment("cluster.name", "docker-cluster")
    .WithEnvironment("node.name", "docker-node")
    .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m")
    .WithEnvironment("xpack.security.enabled", "false")
    .WithEnvironment("xpack.security.http.ssl.enabled", "false")
    .WithEnvironment("xpack.security.transport.ssl.enabled", "false")
    .WithEnvironment("network.host", "0.0.0.0")
    .WithEnvironment("http.port", "9200")
    .WithEnvironment("transport.host", "localhost")
    .WithEnvironment("bootstrap.memory_lock", "true")
    .WithEnvironment("cluster.routing.allocation.disk.threshold_enabled", "false")
    .WithEndpoint(
        "http",
        e =>
        {
            e.TargetPort = 9200;
            e.Port = 9200;
            e.IsProxied = true;
            e.IsExternal = false;
        }
    )
    .WithEndpoint(
        "internal",
        e =>
        {
            e.TargetPort = 9300;
            e.Port = 9300;
            e.IsProxied = true;
            e.IsExternal = false;
        }
    )
    .WithDataVolume("elastic-data");

if (builder.ExecutionContext.IsPublishMode)
{
    elasticsearch.WithLifetime(ContainerLifetime.Persistent);
}

var kibana = builder
    .AddContainer("kibana", "docker.elastic.co/kibana/kibana:8.17.0")
    .WithEnvironment("ELASTICSEARCH_HOSTS", "http://elasticsearch:9200")
    .WithEndpoint(port: 5601, targetPort: 5601, name: "http", isProxied: true, isExternal: true)
    .WithReference(elasticsearch)
    .WaitFor(elasticsearch);

if (builder.ExecutionContext.IsPublishMode)
{
    kibana.WithLifetime(ContainerLifetime.Persistent);
}

var gateway = AddObservedProject<Gateway>("gateway")
    .WithHttpEndpoint(port: 5100)
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/gateway/health");

if (useMonolith)
{
    var api = AddObservedProject<Api>("api")
        .WithReference(bookingPersistMessageDb, "booking-persist-message")
        .WaitFor(bookingPersistMessageDb)
        .WithReference(flightDb, "flight")
        .WaitFor(flightDb)
        .WithReference(passengerDb, "passenger")
        .WaitFor(passengerDb)
        .WithReference(identityDb, "identity")
        .WaitFor(identityDb)
        .WithReference(mongo)
        .WaitFor(mongo)
        .WithReference(eventstore)
        .WaitFor(eventstore)
        .WithReference(rabbitmq)
        .WaitFor(rabbitmq)
        .WithHttpEndpoint(port: 3001)
        .WithHttpsEndpoint(port: 3000);

    api.WithEnvironment("Services__flight__https__0", api.GetEndpoint("https"))
        .WithEnvironment("Services__passenger__https__0", api.GetEndpoint("https"));

    var apiHttp = api.GetEndpoint("http");
    gateway
        .WaitFor(api)
        .WithReference(apiHttp)
        .WithEnvironment("ReverseProxy__Clusters__monolith__Destinations__primary__Address", apiHttp)
        .WithEnvironment(
            "Jwt__MetadataAddress",
            ReferenceExpression.Create($"{apiHttp}/.well-known/openid-configuration")
        );
}
else
{
    var issuer = gateway.GetEndpoint("http");
    var identity = AddModule<Identity_Host>("identity", "Identity", identityDb, "identity")
        .WithHttpEndpoint()
        .WithHttpHealthCheck("/health")
        .WithEnvironment("PostgresOptions__ConnectionStrings__Identity", identityDb)
        .WithEnvironment("AuthOptions__IssuerUri", issuer);
    var identityHttp = identity.GetEndpoint("http");
    var metadata = ReferenceExpression.Create($"{identityHttp}/.well-known/openid-configuration");
    identity.WithEnvironment("Jwt__Authority", issuer).WithEnvironment("Jwt__MetadataAddress", metadata);

    var flight = AddGrpcEndpoints(AddModule<Flight_Host>("flight", "Flight", flightDb, "flight"))
        .WithReference(mongo)
        .WithEnvironment("MongoOptions__ConnectionString", mongo)
        .WithEnvironment("PostgresOptions__ConnectionStrings__Flight", flightDb)
        .WaitFor(mongo)
        .WithHttpHealthCheck("/health/ready", endpointName: "http");
    var passenger = AddGrpcEndpoints(AddModule<Passenger_Host>("passenger", "Passenger", passengerDb, "passenger"))
        .WithReference(mongo)
        .WaitFor(mongo)
        .WithHttpHealthCheck("/health/ready", endpointName: "http");
    // Passenger must bind its UserCreated queue before Identity publishes its seeded users.
    identity.WaitFor(passenger);

    var booking = AddModule<Booking_Host>("booking", "Booking", bookingPersistMessageDb, "booking-persist-message")
        .WithHttpEndpoint()
        .WithReference(mongo)
        .WaitFor(mongo)
        .WithReference(eventstore)
        .WaitFor(eventstore)
        .WithReference(flight.GetEndpoint("grpc"))
        .WaitFor(flight)
        .WithReference(passenger.GetEndpoint("grpc"))
        .WaitFor(passenger)
        .WithEnvironment("Grpc__FlightAddress", "http://_grpc.flight")
        .WithEnvironment("Grpc__PassengerAddress", "http://_grpc.passenger")
        .WithHttpHealthCheck("/health/ready");

    foreach (var client in new[] { gateway, flight, passenger, booking })
    {
        client
            .WithReference(identityHttp)
            .WithEnvironment("Jwt__Authority", issuer)
            .WithEnvironment("Jwt__MetadataAddress", metadata);
    }

    gateway
        .WaitFor(identity)
        .WaitFor(flight)
        .WaitFor(passenger)
        .WaitFor(booking)
        .WithEnvironment("Gateway__EnableMonolithFallback", "false");
    RouteTo(identity, "identity-oidc", "identity-discovery", "identity-api");
    RouteTo(flight, "flight-api");
    RouteTo(passenger, "passenger-api");
    RouteTo(booking, "booking-api");
}

builder.Build().Run();

IResourceBuilder<ProjectResource> AddObservedProject<TProject>(string name)
    where TProject : IProjectMetadata, new()
{
    var collectorAddress = otelCollector.GetEndpoint("otel-grpc").Property(EndpointProperty.HostAndPort);
    var project = builder
        .AddProject<TProject>(
            name,
            options =>
            {
                options.ExcludeLaunchProfile = true;
                options.ExcludeKestrelEndpoints = true;
            }
        )
        .WithEnvironment("ObservabilityOptions__UseOTLPExporter", "true")
        .WithEnvironment(
            "ObservabilityOptions__OTLPOptions__OTLPGrpcExporterEndpoint",
            ReferenceExpression.Create($"http://{collectorAddress}")
        );

    if (builder.ExecutionContext.IsRunMode)
    {
        project.WithEnvironment("ASPNETCORE_ENVIRONMENT", builder.Environment.EnvironmentName);
        if (builder.Configuration["ASPIRE_DASHBOARD_OTLP_ENDPOINT_URL"] is { } dashboardOtlp)
        {
            project
                .WithEnvironment("ObservabilityOptions__UseAspireOTLPExporter", "true")
                .WithEnvironment(
                    "ObservabilityOptions__AspireDashboardOTLPOptions__OTLPGrpcExporterEndpoint",
                    dashboardOtlp
                );
        }
    }

    return project;
}

IResourceBuilder<ProjectResource> AddModule<TProject>(
    string name,
    string module,
    IResourceBuilder<PostgresDatabaseResource> database,
    string connectionName
)
    where TProject : IProjectMetadata, new() =>
    AddObservedProject<TProject>(name)
        .WithReference(database, connectionName)
        .WaitFor(database)
        .WithReference(rabbitmq)
        .WaitFor(rabbitmq)
        .WithEnvironment("MassTransitOptions__Transport", "RabbitMq")
        .WithEnvironment($"Modules__{module}__BackgroundProcessingEnabled", "true");

IResourceBuilder<ProjectResource> AddGrpcEndpoints(IResourceBuilder<ProjectResource> project)
{
    project.WithHttpEndpoint().WithHttpEndpoint(name: "grpc");
    var bindAddress = builder.ExecutionContext.IsRunMode ? "127.0.0.1" : "0.0.0.0";
    var httpPort = project.GetEndpoint("http").Property(EndpointProperty.TargetPort);
    var grpcPort = project.GetEndpoint("grpc").Property(EndpointProperty.TargetPort);
    return project
        .WithEnvironment(
            "Kestrel__Endpoints__Http__Url",
            ReferenceExpression.Create($"http://{bindAddress}:{httpPort}")
        )
        .WithEnvironment(
            "Kestrel__Endpoints__Grpc__Url",
            ReferenceExpression.Create($"http://{bindAddress}:{grpcPort}")
        );
}

void RouteTo(IResourceBuilder<ProjectResource> project, params string[] routes)
{
    var service = project.Resource.Name;
    var http = project.GetEndpoint("http");
    gateway.WithEnvironment($"ReverseProxy__Clusters__{service}__Destinations__primary__Address", http);
    foreach (var route in routes)
    {
        gateway.WithEnvironment($"ReverseProxy__Routes__{route}__ClusterId", service);
    }
}
