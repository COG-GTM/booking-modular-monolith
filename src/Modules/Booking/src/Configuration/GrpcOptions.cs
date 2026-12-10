namespace Booking.Configuration;

public class GrpcOptions
{
    public string FlightAddress { get; set; } = string.Empty;
    public string PassengerAddress { get; set; } = string.Empty;
    public TimeSpan Deadline { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan HealthDeadline { get; set; } = TimeSpan.FromSeconds(2);
}