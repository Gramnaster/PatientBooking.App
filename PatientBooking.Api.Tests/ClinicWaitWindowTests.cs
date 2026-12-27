using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.BackgroundServices;
using Xunit;

namespace PatientBooking.Api.Tests;

// Fifteen minutes of consultations against a thirty minute average wait.
public sealed class ClinicWaitWindowTests
{
    private const long Limit = 30 * 60;
    private static readonly TimeSpan Length = TimeSpan.FromMinutes(15);
    private static readonly DateTimeOffset Noon = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private readonly ClinicWaitWindow window = new(7, Length, TimeSpan.FromMinutes(30));

    [Fact]
    public void Add_AverageExactlyAtTheLimitThenOneSecondOver_AlertsOnlyWhenOver()
    {
        Assert.Null(Add(Noon, Limit));

        ClinicSlaAlertNotification? alert = Add(Noon.AddMinutes(1), Limit + 1);

        Assert.Equal(
            new ClinicSlaAlertNotification(7, Limit + 0.5, Limit, 2, Noon.AddMinutes(-14), Noon.AddMinutes(1)),
            alert
        );
    }

    [Fact]
    public void Add_SampleExactlyOneWindowOld_IsLeftOut()
    {
        Assert.Null(Add(Noon, 0));

        ClinicSlaAlertNotification? alert = Add(Noon + Length, Limit + 1);

        Assert.NotNull(alert);
        Assert.Equal(1, alert.WaitSampleCount);
    }

    [Fact]
    public void Add_SameEventTwice_CountsItOnce()
    {
        Guid id = Guid.NewGuid();
        Assert.Null(window.Add(id, Noon, 0, Noon, mayAlert: true));
        Assert.Null(window.Add(id, Noon, 0, Noon, mayAlert: true));

        ClinicSlaAlertNotification? alert = Add(Noon, 2 * Limit + 2);

        Assert.NotNull(alert);
        Assert.Equal(2, alert.WaitSampleCount);
        Assert.Equal(Limit + 1, alert.AverageWaitSeconds);
    }

    [Fact]
    public void Add_StillOverTheLimit_AlertsAgainOnlyAfterOneWindow()
    {
        Assert.NotNull(Add(Noon, Limit + 1));
        Assert.Null(Add(Noon.AddMinutes(5), Limit + 1));
        Assert.Null(Add(Noon + Length - TimeSpan.FromSeconds(1), Limit + 1));
        Assert.NotNull(Add(Noon + Length, Limit + 1));
    }

    [Fact]
    public void Add_RecoveredThenOverAgain_RaisesANewAlert()
    {
        Assert.NotNull(Add(Noon, Limit + 1));
        Assert.Null(Add(Noon.AddMinutes(16), 60));
        Assert.Null(Add(Noon.AddMinutes(20), 60));

        ClinicSlaAlertNotification? alert = Add(Noon.AddMinutes(21), 4 * Limit);

        Assert.NotNull(alert);
        Assert.Equal(Noon.AddMinutes(21), alert.WindowEndUtc);
    }

    [Fact]
    public void Add_LateEventInsideTheWindow_CountsWithoutMovingTheEnd()
    {
        Assert.Null(Add(Noon, 0));

        ClinicSlaAlertNotification? alert = Add(Noon.AddMinutes(-10), 2 * Limit + 2, now: Noon);

        Assert.NotNull(alert);
        Assert.Equal(Noon, alert.WindowEndUtc);
        Assert.Null(Add(Noon.AddMinutes(-15), 100 * Limit, now: Noon));
    }

    // An alert that was never sent must not silence the live one after it.
    [Fact]
    public void Add_BreachThatMayNotAlert_LeavesTheNextOneFree()
    {
        Assert.Null(window.Add(Guid.NewGuid(), Noon, Limit + 1, Noon, mayAlert: false));
        Assert.NotNull(Add(Noon.AddMinutes(1), Limit + 1));
    }

    [Fact]
    public void Add_EventFromAClockThatRunsAhead_NeverMovesTheEndPastNowAndLeavesOnItsOwnTime()
    {
        Guid ahead = Guid.NewGuid();
        DateTimeOffset at = Noon.AddMinutes(10);
        Assert.Null(window.Add(ahead, at, 0, Noon, mayAlert: true));
        Assert.Equal(Noon, window.EndUtc);

        // Its duplicate changes nothing while it still counts.
        Assert.Null(window.Add(ahead, at, 0, Noon.AddMinutes(5), mayAlert: true));
        Assert.Equal(Noon, window.EndUtc);

        ClinicSlaAlertNotification? alert = Add(at + Length, Limit + 1);
        Assert.NotNull(alert);
        Assert.Equal(1, alert.WaitSampleCount);

        // Nor does it after the original left the window.
        Assert.Null(window.Add(ahead, at, 100 * Limit, at + Length, mayAlert: true));
    }

    private ClinicSlaAlertNotification? Add(DateTimeOffset at, long waitSeconds, DateTimeOffset? now = null) =>
        window.Add(Guid.NewGuid(), at, waitSeconds, now ?? at, mayAlert: true);
}
