using CsCheck;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using Xunit;

namespace PatientBooking.Api.Tests;

// Waitlist state machine rules. No database or Docker.
public sealed class WaitlistEntryTests
{
    private const int Iterations = 200;
    private const int DurationMinutes = 45;
    private const string InvalidTransition = "waitlist.invalid-status-transition";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SlotStart = Now.AddDays(1);
    private static readonly DateOnly SlotDate = new(2026, 12, 23);
    private static readonly DateTimeOffset Expiry = Now.AddMinutes(15);
    private static readonly WaitlistAction[] Actions = [.. Enum.GetValues<WaitlistAction>()];

    // Legal moves; Accept and Expire also depend on the clock.
    private static readonly Dictionary<(WaitlistStatus From, WaitlistAction Action), WaitlistStatus> LegalMoves = new()
    {
        [(WaitlistStatus.Waiting, WaitlistAction.Offer)] = WaitlistStatus.Offered,
        [(WaitlistStatus.Waiting, WaitlistAction.Cancel)] = WaitlistStatus.Cancelled,
        [(WaitlistStatus.Offered, WaitlistAction.Accept)] = WaitlistStatus.Claimed,
        [(WaitlistStatus.Offered, WaitlistAction.Expire)] = WaitlistStatus.Expired,
        [(WaitlistStatus.Offered, WaitlistAction.ReturnToWaiting)] = WaitlistStatus.Waiting,
        [(WaitlistStatus.Offered, WaitlistAction.Cancel)] = WaitlistStatus.Cancelled,
    };

    private enum WaitlistAction
    {
        Offer,
        Accept,
        Expire,
        ReturnToWaiting,
        Cancel,
    }

    [Fact]
    public void Transitions_AnyActionSequenceAndClock_FollowTableAndFailuresChangeNothing()
    {
        // Clock offsets in seconds from the offer's expiry, dense around the boundary.
        Gen<int> clock = Gen.OneOf(Gen.Int[-800, 800], Gen.Int[-2, 2]);
        Gen.Select(Gen.Int[0, Actions.Length - 1], clock).Array[1, 12].Sample(
            steps =>
            {
                WaitlistEntry entry = NewEntry();
                foreach ((int actionIndex, int offset) in steps)
                {
                    WaitlistAction action = Actions[actionIndex];
                    WaitlistStatus from = entry.Status;
                    var before = Snapshot(entry);
                    string? expectedError = ExpectedError(from, action, offset);

                    Outcome outcome = Apply(entry, action, Expiry.AddSeconds(offset));

                    if (expectedError is null)
                    {
                        Assert.IsType<Success>(outcome.Value);
                        Assert.Equal(LegalMoves[(from, action)], entry.Status);
                    }
                    else
                    {
                        Assert.Equal(expectedError, Assert.IsType<ConflictError>(outcome.Value).Code);
                        Assert.Equal(before, Snapshot(entry));
                    }
                }
            },
            iter: Iterations
        );
    }

    [Fact]
    public void AcceptAndExpire_AnyInstant_ExactlyOneIsLegal()
    {
        Gen.OneOf(Gen.Int[-2_000_000_000, 2_000_000_000], Gen.Int[-20, 20]).Sample(
            ticks =>
            {
                DateTimeOffset at = Expiry.AddTicks(ticks);
                bool accepted = OfferedEntry().Accept(at).Value is Success;
                bool expired = OfferedEntry().Expire(at).Value is Success;

                Assert.NotEqual(accepted, expired);
                Assert.Equal(ticks < 0, accepted);
            },
            iter: Iterations
        );
    }

    [Fact]
    public void OfferSlot_WaitingEntry_StoresSlotForItsOwnDurationAndMicrosecondExpiry()
    {
        WaitlistEntry entry = NewEntry();

        Assert.IsType<Success>(entry.OfferSlot(SlotStart, Expiry.AddTicks(7), Now).Value);

        Assert.Equal(SlotStart, entry.OfferedSlotStartUtc);
        Assert.Equal(SlotStart.AddMinutes(DurationMinutes), entry.OfferedSlotEndUtc);
        Assert.Equal(Expiry, entry.OfferExpiresAtUtc);
    }

    [Fact]
    public void OfferSlot_WrongDateOrWindow_Throws()
    {
        WaitlistEntry entry = NewEntry();

        Assert.Throws<ArgumentOutOfRangeException>(() => entry.OfferSlot(SlotStart.AddDays(1), Expiry, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => entry.OfferSlot(SlotStart, Now, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => entry.OfferSlot(SlotStart, SlotStart.AddSeconds(1), Now));
        Assert.Equal(WaitlistStatus.Waiting, entry.Status);
    }

    [Fact]
    public void ReturnToWaiting_OfferedEntry_ClearsOfferAndKeepsPlaceInLine()
    {
        WaitlistEntry entry = OfferedEntry();

        Assert.IsType<Success>(entry.ReturnToWaiting().Value);

        Assert.Null(entry.OfferedSlotStartUtc);
        Assert.Null(entry.OfferedSlotEndUtc);
        Assert.Null(entry.OfferExpiresAtUtc);
        Assert.Equal(Now, entry.CreatedAtUtc);
    }

    [Fact]
    public void Create_InvalidDurationOrPastDate_ThrowsAndTodayIsAllowed()
    {
        var today = DateOnly.FromDateTime(Now.UtcDateTime);

        Assert.Throws<ArgumentOutOfRangeException>(() => WaitlistEntry.Create(1, 1, SlotDate, 20, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => WaitlistEntry.Create(1, 1, today.AddDays(-1), 30, Now));
        Assert.Equal("waitlist.date-in-past", WaitlistEntry.ValidatePreferredDate(today.AddDays(-1), Now)?.Code);
        Assert.Equal(WaitlistStatus.Waiting, WaitlistEntry.Create(1, 1, today, 30, Now).Status);
    }

    private static WaitlistEntry NewEntry() => WaitlistEntry.Create(1, 1, SlotDate, DurationMinutes, Now);

    private static WaitlistEntry OfferedEntry()
    {
        WaitlistEntry entry = NewEntry();
        Assert.IsType<Success>(entry.OfferSlot(SlotStart, Expiry, Now).Value);
        return entry;
    }

    private static string? ExpectedError(WaitlistStatus from, WaitlistAction action, int offset)
    {
        if (!LegalMoves.ContainsKey((from, action)))
        {
            return InvalidTransition;
        }

        if (action == WaitlistAction.Accept && offset >= 0)
        {
            return "waitlist.offer-expired";
        }

        return action == WaitlistAction.Expire && offset < 0 ? "waitlist.offer-still-active" : null;
    }

    private static Outcome Apply(WaitlistEntry entry, WaitlistAction action, DateTimeOffset at) =>
        action switch
        {
            WaitlistAction.Offer => entry.OfferSlot(SlotStart, Expiry, Now),
            WaitlistAction.Accept => entry.Accept(at),
            WaitlistAction.Expire => entry.Expire(at),
            WaitlistAction.ReturnToWaiting => entry.ReturnToWaiting(),
            WaitlistAction.Cancel => entry.Cancel(),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown action."),
        };

    private static (WaitlistStatus Status, DateTimeOffset? Start, DateTimeOffset? End, DateTimeOffset? Expires) Snapshot(
        WaitlistEntry entry
    ) => (entry.Status, entry.OfferedSlotStartUtc, entry.OfferedSlotEndUtc, entry.OfferExpiresAtUtc);
}
