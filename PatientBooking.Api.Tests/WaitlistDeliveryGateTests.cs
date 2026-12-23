using PatientBooking.Api.BackgroundServices;
using Xunit;

namespace PatientBooking.Api.Tests;

// The matching worker's channel gate. No broker or Docker.
public sealed class WaitlistDeliveryGateTests
{
    [Fact]
    public async Task SettleAsync_WhileAnotherSettlementRuns_WaitsForIt()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using WaitlistMatchingWorker.DeliveryGate gate = new();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool hasSecondStarted = false;
        Task first = gate.SettleAsync(async _ => await release.Task, ct);

        Task second = gate.SettleAsync(
            _ =>
            {
                hasSecondStarted = true;
                return ValueTask.CompletedTask;
            },
            ct
        );

        Assert.False(hasSecondStarted);
        release.SetResult();
        await Task.WhenAll(first, second);
        Assert.True(hasSecondStarted);
    }

    [Fact]
    public async Task DrainAsync_WithRunningHandlers_CompletesAfterTheLastExits()
    {
        using WaitlistMatchingWorker.DeliveryGate gate = new();
        Assert.True(gate.TryEnter());
        Assert.True(gate.TryEnter());

        Task drain = gate.DrainAsync();

        Assert.False(drain.IsCompleted);
        Assert.False(gate.TryEnter());
        gate.Exit();
        Assert.False(drain.IsCompleted);
        gate.Exit();
        await drain;
    }
}
