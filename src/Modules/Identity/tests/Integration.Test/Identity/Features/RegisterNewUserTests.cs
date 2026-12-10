using System.Threading.Tasks;
using Api;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using FluentAssertions;
using Identity.Data;
using Integration.Test.Fakes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Passenger.Data;
using Xunit;

namespace Integration.Test.Identity.Features;

public class RegisterNewUserTests : IdentityIntegrationTestBase
{
    public RegisterNewUserTests(
        TestWriteFixture<Program, IdentityContext> integrationTestFactory) : base(integrationTestFactory)
    {
    }

    protected override void RegisterTestsServices(IServiceCollection services)
    {
        services.PostConfigure<PersistMessageOptions>(options => options.Interval = 1);
    }

    [Fact]
    public async Task should_create_new_user_to_db_and_publish_message_to_broker()
    {
        // Arrange
        var command = new FakeRegisterNewUserCommand().Generate();

        // Act
        var response = await Fixture.SendAsync(command);

        // Assert
        response?.Should().NotBeNull();
        response?.Username.Should().Be(command.Username);

        (await Fixture.WaitForPublishing<UserCreated>()).Should().Be(true);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var scope = Fixture.ServiceProvider.CreateAsyncScope();
        var passengerDb = scope.ServiceProvider.GetRequiredService<PassengerDbContext>();
        while (true)
        {
            var passenger = await passengerDb.Passengers.SingleOrDefaultAsync(
                x => x.PassportNumber.Value == command.PassportNumber,
                timeout.Token
            );
            if (passenger is not null)
            {
                passenger.Name.Value.Should().Be($"{command.FirstName} {command.LastName}");
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), timeout.Token);
        }
    }
}
