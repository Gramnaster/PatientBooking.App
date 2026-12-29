using Xunit;

namespace PatientBooking.ConformanceTests;

// Polls an observable condition, so a test never guesses how long something takes.
internal static class Eventually
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);

    public static async Task TrueAsync(Func<Task<bool>> condition, string expectation)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        long started = TimeProvider.System.GetTimestamp();
        while (!await condition())
        {
            Assert.True(
                TimeProvider.System.GetElapsedTime(started) < Deadline,
                $"Timed out waiting until {expectation}."
            );
            await Task.Delay(PollInterval, ct);
        }
    }
}
