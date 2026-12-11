using System;
using System.Linq;
using System.Threading.Tasks;
using Api;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using FluentAssertions;
using Identity;
using Identity.Data;
using Integration.Test.Fakes;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Passenger;
using Passenger.Data;
using Xunit;

namespace Integration.Test.Identity.Features;

public class UserCreatedToPassengerTests : IdentityIntegrationTestBase
{
    public UserCreatedToPassengerTests(TestWriteFixture<Program, IdentityContext> integrationTestFactory)
        : base(integrationTestFactory) { }

    [Fact]
    public async Task should_flow_user_created_from_identity_outbox_to_passenger_over_rabbitmq()
    {
        // Arrange
        var command = new FakeRegisterNewUserCommand().Generate() with
        {
            Username = $"rabbit-{Guid.NewGuid():N}"[..20],
            Email = $"{Guid.NewGuid():N}@test.com",
            PassportNumber = Guid.NewGuid().ToString("N")[^10..],
        };

        // Act
        await Fixture.SendAsync(command);

        // Assert
        Fixture.ServiceProvider.GetRequiredService<IBus>().Address.Scheme.Should().Be("rabbitmq");

        (
            await Fixture.WaitUntilConditionMet(async () =>
            {
                using var scope = Fixture.ServiceProvider.CreateScope();
                var passengerDbContext = scope.ServiceProvider.GetRequiredService<PassengerDbContext>();

                return await passengerDbContext
                    .Passengers.AsNoTracking()
                    .AnyAsync(x => x.PassportNumber.Value == command.PassportNumber);
            })
        ).Should().BeTrue();

        // The outbox row id is the broker MessageId, so Passenger's inbox row is keyed by it.
        using var scope = Fixture.ServiceProvider.CreateScope();
        var persistMessageDbContext = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<IdentityRoot>>();
        var passengerInbox = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<PassengerRoot>>();

        var outboxIds = await persistMessageDbContext
            .PersistMessage.AsNoTracking()
            .Where(x =>
                x.DeliveryType == MessageDeliveryType.Outbox
                && x.DataType.EndsWith("UserCreated")
                && x.Data.Contains(command.PassportNumber)
            )
            .Select(x => x.Id)
            .ToListAsync();

        outboxIds.Should().ContainSingle();

        var inboxId = InboxMessageId.Create(
            outboxIds[0],
            new Uri("rabbitmq://localhost/passenger-register-new-user-handler")
        );

        (
            await passengerInbox.PersistMessage.AnyAsync(x =>
                x.Id == inboxId && x.DeliveryType == MessageDeliveryType.Inbox
            )
        )
            .Should()
            .BeTrue();
    }
}
