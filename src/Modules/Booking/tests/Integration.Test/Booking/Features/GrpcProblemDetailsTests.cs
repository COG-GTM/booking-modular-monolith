using System.Net;
using System.Net.Http.Json;
using BuildingBlocks.ProblemDetails;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Integration.Test.Booking.Features;

public class GrpcProblemDetailsTests
{
    [Theory]
    [InlineData(StatusCode.DeadlineExceeded, HttpStatusCode.GatewayTimeout)]
    [InlineData(StatusCode.InvalidArgument, HttpStatusCode.BadRequest)]
    public async Task Maps_grpc_failures_to_http_problem_details(StatusCode grpcStatus, HttpStatusCode httpStatus)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        await using var app = builder.Build();
        app.UseCustomProblemDetails();
        app.MapGet("/", () => Task.FromException(new RpcException(new Status(grpcStatus, "Upstream failure"))));
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/");

        Assert.Equal(httpStatus, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal((int)httpStatus, problem?.Status);
    }
}
