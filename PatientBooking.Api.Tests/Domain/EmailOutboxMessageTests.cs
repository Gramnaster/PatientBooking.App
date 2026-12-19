using PatientBooking.Api.Domain;
using Xunit;

namespace PatientBooking.Api.Tests.Domain;

public sealed class EmailOutboxMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MarkDispatched_AfterFailedAttempt_CountsAttemptAndClearsError()
    {
        EmailOutboxMessage message = new() { Id = Guid.CreateVersion7(), Recipient = "a@example.test" };
        message.RecordDispatchFailure("Publish was not confirmed by the broker.");

        message.MarkDispatched(Now);

        Assert.Equal((2, Now, (string?)null), (message.DispatchAttempts, message.DispatchedAtUtc, message.LastError));
        Assert.Null(message.ExpiredAtUtc);
    }

    [Fact]
    public void RecordDispatchFailure_PendingMessage_CountsAttemptAndStaysPending()
    {
        EmailOutboxMessage message = new() { Id = Guid.CreateVersion7() };

        message.RecordDispatchFailure("Payload deserialized to null.");

        Assert.Equal((1, "Payload deserialized to null."), (message.DispatchAttempts, message.LastError));
        Assert.Null(message.DispatchedAtUtc);
        Assert.Null(message.ExpiredAtUtc);
    }

    [Fact]
    public void MarkExpired_PendingMessage_StopsPollingWithoutCountingAnAttempt()
    {
        EmailOutboxMessage message = new() { Id = Guid.CreateVersion7() };

        message.MarkExpired(Now);

        Assert.Equal((Now, "Expired before dispatch."), (message.ExpiredAtUtc, message.LastError));
        Assert.Equal(0, message.DispatchAttempts);
        Assert.Null(message.DispatchedAtUtc);
    }
}
