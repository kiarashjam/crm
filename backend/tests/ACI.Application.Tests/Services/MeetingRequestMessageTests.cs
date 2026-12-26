using ACI.Application.Services;

namespace ACI.Application.Tests.Services;

/// <summary>Of a request for a meeting from the website, only the message is in the person's own words.</summary>
public class MeetingRequestMessageTests
{
    private const string Report = "Requested on aci.example.\nWhen: Thursday 14 January 2027, 14:00 (UTC+01:00)\nHow: Video call\nEmail: ida@example.com\nLanguage: French\n";

    [Theory]
    [InlineData(Report + "Message:\nWe look for a room.\n\nBooking reference: is that needed?\nBooking reference: b-1", "We look for a room.\n\nBooking reference: is that needed?")]
    [InlineData(Report + "Message:\nWe look for a room, and the text is so long that it was cut o", "We look for a room, and the text is so long that it was cut o")]
    [InlineData(Report + "Booking reference: b-1", "")]
    [InlineData(null, "")]
    public void TheMessageIsWhatStandsBetweenTheLinesOfTheApp(string? details, string message) =>
        MeetingBookingService.MessageIn(details, "b-1").Should().Be(message);
}
