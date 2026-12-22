using CsCheck;
using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using Xunit;

namespace PatientBooking.Api.Tests;

// Property-based checks over the Domain rules. No database or Docker: pure entity behavior with whole-second UTC inputs.
public sealed class DomainPropertyTests
{
    private const int Iterations = 200;
    private const int SecondsPerHour = 3600;
    private const int SecondsPerDay = 86400;
    private const int MinimumNoticeSeconds = 6 * SecondsPerHour;
    private const int BaseSecondOfDay = 8 * SecondsPerHour;
    private const int DaysPerWeek = 7;
    private const int LastMinuteOfDay = 1439;

    private static readonly DateTimeOffset Base = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly BaseDate = new(2026, 12, 19);

    private static readonly DayOfWeek[] Days = [.. Enum.GetValues<DayOfWeek>()];

    // Wide leads exercise both sides of the window; the narrow band sits on the 6-hour boundary.
    private static readonly Gen<int> LeadSeconds = Gen.OneOf(
        Gen.Int[-3 * SecondsPerDay, 3 * SecondsPerDay],
        Gen.Int[MinimumNoticeSeconds - 10, MinimumNoticeSeconds + 10]
    );

    // Seconds from "now" to the appointment start, dense around both the start and the 6-hour boundary.
    private static readonly Gen<int> TransitionLeadSeconds = Gen.OneOf(LeadSeconds, Gen.Int[-10, 10]);

    // The only legal moves. Cancel and MarkNoShow also carry a time condition, checked separately.
    private static readonly Dictionary<(BookingStatus From, BookingAction Action), BookingStatus> LegalMoves = new()
    {
        [(BookingStatus.Scheduled, BookingAction.Cancel)] = BookingStatus.Cancelled,
        [(BookingStatus.Scheduled, BookingAction.CheckIn)] = BookingStatus.CheckedIn,
        [(BookingStatus.CheckedIn, BookingAction.StartConsultation)] = BookingStatus.InConsultation,
        [(BookingStatus.InConsultation, BookingAction.Complete)] = BookingStatus.Completed,
        [(BookingStatus.Scheduled, BookingAction.MarkNoShow)] = BookingStatus.NoShow,
    };

    private enum BookingAction
    {
        Cancel,
        CheckIn,
        StartConsultation,
        Complete,
        MarkNoShow,
    }

    // (isOpen, open minute, close minute) for one day; consumers shape it into a valid or a defective window.
    private static readonly Gen<(bool IsOpen, int OpenMinute, int Seed)> DayShape = Gen.Select(
        Gen.Bool,
        Gen.Int[0, LastMinuteOfDay - 1],
        Gen.Int[1, LastMinuteOfDay]
    );

    [Fact]
    public void Cancel_AnyLeadTime_SucceedsExactlyWhenAtLeastSixHoursAhead()
    {
        Gen.Select(LeadSeconds, Gen.Bool, Gen.Int[-12, 14]).Sample(
            c =>
            {
                (int lead, bool isFirstTime, int offsetHours) = c;
                DateTimeOffset start = Base.AddSeconds(lead).ToOffset(TimeSpan.FromHours(offsetHours));
                Booking booking = Booking.Create(1, 1, "BK-1", start, "key-1", isFirstTime, Base);
                bool expectCancelled = lead >= MinimumNoticeSeconds;
                var itemsBefore = booking.LineItems.ToList();
                Assert.NotEmpty(itemsBefore);

                Outcome outcome = booking.Cancel(Base);

                var itemsAfter = booking.LineItems.ToList();
                Assert.Equal(itemsBefore.Count, itemsAfter.Count);
                Assert.All(itemsBefore.Zip(itemsAfter), pair => Assert.Same(pair.First, pair.Second));

                if (expectCancelled)
                {
                    Assert.IsType<Success>(outcome.Value);
                    Assert.Equal(Base, booking.DeletedAtUtc);
                    Assert.Equal(Base, booking.UpdatedAtUtc);
                    Assert.All(itemsAfter, item => Assert.Equal(Base, item.DeletedAtUtc));
                    Assert.Equal(
                        "bookings.already-cancelled",
                        Assert.IsType<ConflictError>(booking.Cancel(Base).Value).Code
                    );
                }
                else
                {
                    Assert.Equal(
                        "bookings.cancellation-window-closed",
                        Assert.IsType<ConflictError>(outcome.Value).Code
                    );
                    Assert.Null(booking.DeletedAtUtc);
                    Assert.Null(booking.UpdatedAtUtc);
                    Assert.All(itemsAfter, item => Assert.Null(item.DeletedAtUtc));
                }
            },
            iter: Iterations
        );
    }

    [Fact]
    public void Transition_AnyStatusActionAndTime_FollowsTableAndFailuresChangeNothing()
    {
        Gen.Select(TransitionLeadSeconds, Gen.Bool).Sample(
            c =>
            {
                (int lead, bool isFirstTime) = c;
                DateTimeOffset start = Base.AddDays(10);
                DateTimeOffset now = start.AddSeconds(-lead);
                foreach (BookingStatus from in Enum.GetValues<BookingStatus>())
                {
                    foreach (BookingAction action in Enum.GetValues<BookingAction>())
                    {
                        AssertTransition(BookingIn(from, start, isFirstTime), action, lead, now);
                    }
                }
            },
            iter: Iterations
        );
    }

    [Fact]
    public void Duration_AnyMinutes_IsAcceptedExactlyForQuarterHoursUpToTwoHours()
    {
        int[] allowed = [15, 30, 45, 60, 75, 90, 105, 120];

        // The second generator concentrates on multiples of 15, including -15, 0, 15, 120 and 135.
        Gen.OneOf(Gen.Int[-240, 360], Gen.Int[-2, 10].Select(quarters => quarters * 15)).Sample(
            minutes =>
            {
                AppError? error = Booking.ValidateDuration(minutes);
                if (allowed.Contains(minutes))
                {
                    Assert.Null(error);
                    Booking booking = Booking.Create(1, 1, "BK-3", Base, "key-3", false, Base, minutes);
                    Assert.Equal(Base.AddMinutes(minutes), booking.AppointmentEndUtc);
                }
                else
                {
                    Assert.Equal("bookings.invalid-duration", error?.Code);
                    Assert.Throws<ArgumentOutOfRangeException>(
                        () => Booking.Create(1, 1, "BK-3", Base, "key-3", false, Base, minutes)
                    );
                }
            },
            iter: Iterations
        );
    }

    [Fact]
    public void Create_AnyAppointmentTime_ChargesStandardFeePlusFirstTimeSurchargeOnUtcDate()
    {
        Gen.Select(Gen.Int[-30 * SecondsPerDay, 30 * SecondsPerDay], Gen.Bool, Gen.Int[-12, 14]).Sample(
            c =>
            {
                (int shiftSeconds, bool isFirstTime, int offsetHours) = c;
                DateTimeOffset start = Base.AddSeconds(shiftSeconds).ToOffset(TimeSpan.FromHours(offsetHours));

                Booking booking = Booking.Create(1, 1, "BK-2", start, "key-2", isFirstTime, Base);

                Assert.Equal(isFirstTime ? 2 : 1, booking.LineItems.Count);
                Assert.Equal(isFirstTime ? 95.00m : 75.00m, booking.LineItems.Sum(item => item.Price));
                Assert.Equal(isFirstTime, booking.LineItems.Any(item => item.LineItemType == LineItemType.FirstTime));
                // The date follows the UTC instant, never the caller's offset: floor-divide the seconds since UTC midnight.
                int dayShift = (int)Math.Floor((BaseSecondOfDay + shiftSeconds) / (double)SecondsPerDay);
                Assert.Equal(BaseDate.AddDays(dayShift), booking.AppointmentDateUtc);
            },
            iter: Iterations
        );
    }

    [Fact]
    public void ReplaceOperatingHours_ValidWeek_SucceedsAndAppliesEveryWindow()
    {
        Gen.Select(DayShape.Array[DaysPerWeek], Gen.Int[0, DaysPerWeek - 1]).Sample(
            c =>
            {
                (var shapes, int rotation) = c;
                Clinic clinic = Clinic.Create("North", "1 Main St", Base);
                List<OperatingWindow> week = BuildWeek(shapes, rotation);

                Outcome outcome = clinic.ReplaceOperatingHours(week);

                Assert.IsType<Success>(outcome.Value);
                Assert.All(week, window =>
                {
                    ClinicOperatingHours stored = Assert.Single(
                        clinic.OperatingHours,
                        h => h.DayOfWeek == window.DayOfWeek
                    );
                    Assert.Equal((window.OpenTime, window.CloseTime), (stored.OpenTime, stored.CloseTime));
                });
            },
            iter: Iterations
        );
    }

    [Fact]
    public void ReplaceOperatingHours_OneDefectiveDay_RejectsWholeWeekAndKeepsHours()
    {
        Gen.Select(DayShape.Array[DaysPerWeek], Gen.Int[0, DaysPerWeek - 1], Gen.Int[0, 2]).Sample(
            c =>
            {
                (var shapes, int defectIndex, int defectKind) = c;
                Clinic clinic = Clinic.Create("North", "1 Main St", Base);
                var before = SnapshotHours(clinic);
                List<OperatingWindow> week = BuildWeek(shapes, 0);
                (bool _, int openMinute, int seed) = shapes[defectIndex];
                DayOfWeek day = week[defectIndex].DayOfWeek;
                TimeOnly open = AtMinute(openMinute);
                TimeOnly closeNotAfterOpen = AtMinute(Math.Min(openMinute, seed));
                week[defectIndex] = defectKind switch
                {
                    0 => new OperatingWindow(day, open, closeNotAfterOpen),
                    1 => new OperatingWindow(day, open, null),
                    _ => new OperatingWindow(day, null, open),
                };
                string expectedCode = defectKind == 0
                    ? "clinics.operating-hours-out-of-order"
                    : "clinics.operating-hours-partial";

                Outcome outcome = clinic.ReplaceOperatingHours(week);

                Assert.Equal(expectedCode, Assert.IsType<BadRequestError>(outcome.Value).Code);
                Assert.Equal(before, SnapshotHours(clinic));
            },
            iter: Iterations
        );
    }

    [Fact]
    public void ReplaceOperatingHours_WeekWithoutExactlyOneWindowPerDay_ReturnsIncompleteWeekAndKeepsHours()
    {
        // Kind 0 truncates the week, kind 1 repeats a day in place of another, kind 2 appends an eighth window.
        Gen.Select(DayShape.Array[DaysPerWeek], Gen.Int[0, DaysPerWeek - 1], Gen.Int[0, 2]).Sample(
            c =>
            {
                (var shapes, int index, int kind) = c;
                Clinic clinic = Clinic.Create("North", "1 Main St", Base);
                var before = SnapshotHours(clinic);
                List<OperatingWindow> week = BuildWeek(shapes, 0);
                switch (kind)
                {
                    case 0:
                        week.RemoveAt(index);
                        break;
                    case 1:
                        week[index] = week[(index + 1) % DaysPerWeek];
                        break;
                    default:
                        week.Add(week[index]);
                        break;
                }

                Outcome outcome = clinic.ReplaceOperatingHours(week);

                Assert.Equal(
                    "clinics.operating-hours-incomplete-week",
                    Assert.IsType<BadRequestError>(outcome.Value).Code
                );
                Assert.Equal(before, SnapshotHours(clinic));
            },
            iter: Iterations
        );
    }

    [Fact]
    public void IsActive_IssuedToken_IsActiveExactlyBeforeBothSlidingExpiryAndSessionCap()
    {
        Gen.Select(
            Gen.Int[1, 30 * SecondsPerDay],
            Gen.Int[-SecondsPerHour, 60 * SecondsPerDay],
            Gen.Int[-SecondsPerHour, 70 * SecondsPerDay]
        ).Sample(
            c =>
            {
                (int slidingSeconds, int capSeconds, int probeSeconds) = c;
                DateTimeOffset cap = Base.AddSeconds(capSeconds);
                DateTimeOffset slidingEnd = Base.AddSeconds(slidingSeconds);
                DateTimeOffset probe = Base.AddSeconds(probeSeconds);

                RefreshToken token = RefreshToken.Issue(
                    "user-1",
                    "hash-1",
                    Base,
                    TimeSpan.FromSeconds(slidingSeconds),
                    cap
                );

                Assert.Equal(cap, token.SessionExpiresAtUtc);
                Assert.Equal(probe < slidingEnd && probe < cap, token.IsActive(probe));
                Assert.False(token.IsActive(cap));
            },
            iter: Iterations
        );
    }

    [Fact]
    public void Issue_SlidingEndBeyondCap_ClampsExpiryToCap()
    {
        Gen.Select(Gen.Int[SecondsPerHour, 10 * SecondsPerDay], Gen.Int[1, 20 * SecondsPerDay]).Sample(
            c =>
            {
                (int capSeconds, int excessSeconds) = c;
                DateTimeOffset cap = Base.AddSeconds(capSeconds);

                RefreshToken token = RefreshToken.Issue(
                    "user-1",
                    "hash-1",
                    Base,
                    TimeSpan.FromSeconds(capSeconds + excessSeconds),
                    cap
                );

                Assert.Equal(cap, token.ExpiresAtUtc);
            },
            iter: Iterations
        );
    }

    // Models the rotation contract (the real path needs the database): the cap read from the old row is carried forward unchanged.
    [Fact]
    public void IsActive_RotationChainContract_NeverOutlivesTheOriginalSessionCap()
    {
        Gen.Select(
            Gen.Int[1, 3 * SecondsPerDay],
            Gen.Int[SecondsPerHour, 10 * SecondsPerDay],
            Gen.Int[1, 2 * SecondsPerDay].Array[1, 12]
        ).Sample(
            c =>
            {
                (int slidingSeconds, int capSeconds, int[] steps) = c;
                TimeSpan sliding = TimeSpan.FromSeconds(slidingSeconds);
                DateTimeOffset cap = Base.AddSeconds(capSeconds);
                DateTimeOffset now = Base;
                RefreshToken token = RefreshToken.Issue("user-1", "hash-0", now, sliding, cap);

                foreach (int step in steps)
                {
                    Assert.True(token.ExpiresAtUtc <= cap);
                    now = now.AddSeconds(step);
                    if (!token.IsActive(now))
                    {
                        Assert.False(token.IsActive(cap));
                        break;
                    }

                    // Mirrors RefreshSessionHandler: the replacement takes the old row's cap, never a fresh one.
                    RefreshToken previous = token;
                    previous.Revoke(now, "next");
                    token = RefreshToken.Issue(
                        "user-1",
                        "hash-next",
                        now,
                        sliding,
                        previous.SessionExpiresAtUtc!.Value
                    );

                    Assert.False(previous.IsActive(now));
                    Assert.Equal(cap, token.SessionExpiresAtUtc);
                }

                Assert.True(token.ExpiresAtUtc <= cap);
                Assert.False(token.IsActive(cap));
            },
            iter: Iterations
        );
    }

    [Fact]
    public void IsActive_LegacyTokenWithoutSessionCap_IsActiveExactlyBeforeItsOwnExpiry()
    {
        Gen.Select(Gen.Int[-SecondsPerDay, 30 * SecondsPerDay], Gen.Int[-2 * SecondsPerDay, 40 * SecondsPerDay]).Sample(
            c =>
            {
                (int expirySeconds, int probeSeconds) = c;
                DateTimeOffset expiry = Base.AddSeconds(expirySeconds);
                DateTimeOffset probe = Base.AddSeconds(probeSeconds);
                RefreshToken token = new() { UserId = "user-1", TokenHash = "legacy", ExpiresAtUtc = expiry };

                Assert.Equal(probe < expiry, token.IsActive(probe));
            },
            iter: Iterations
        );
    }

    [Fact]
    public void Revoke_AnyToken_IsNeverActiveAgainAndKeepsFirstRevocation()
    {
        Gen.Select(
            Gen.Int[1, 30 * SecondsPerDay],
            Gen.Int[0, 5 * SecondsPerDay],
            Gen.Int[0, 5 * SecondsPerDay],
            Gen.Int[-SecondsPerDay, 40 * SecondsPerDay]
        ).Sample(
            c =>
            {
                (int slidingSeconds, int firstRevokeSeconds, int secondRevokeSeconds, int probeSeconds) = c;
                DateTimeOffset firstRevoke = Base.AddSeconds(firstRevokeSeconds);
                RefreshToken token = RefreshToken.Issue(
                    "user-1",
                    "hash-1",
                    Base,
                    TimeSpan.FromSeconds(slidingSeconds),
                    Base.AddSeconds(60 * SecondsPerDay)
                );

                token.Revoke(firstRevoke, "first");
                token.Revoke(Base.AddSeconds(secondRevokeSeconds), "second");

                Assert.Equal(firstRevoke, token.RevokedAtUtc);
                Assert.Equal("first", token.ReplacedByTokenHash);
                Assert.False(token.IsActive(Base.AddSeconds(probeSeconds)));
            },
            iter: Iterations
        );
    }

    // Drives the entity to `status` through its own methods, at times well clear of the probe window.
    private static Booking BookingIn(BookingStatus status, DateTimeOffset start, bool isFirstTime)
    {
        Booking booking = Booking.Create(1, 1, "BK-4", start, "key-4", isFirstTime, Base);
        DateTimeOffset setup = start.AddDays(-5);
        BookingAction[] path = status switch
        {
            BookingStatus.Scheduled => [],
            BookingStatus.CheckedIn => [BookingAction.CheckIn],
            BookingStatus.InConsultation => [BookingAction.CheckIn, BookingAction.StartConsultation],
            BookingStatus.Completed =>
                [BookingAction.CheckIn, BookingAction.StartConsultation, BookingAction.Complete],
            BookingStatus.Cancelled => [BookingAction.Cancel],
            BookingStatus.NoShow => [BookingAction.MarkNoShow],
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "No path to this status."),
        };

        foreach (BookingAction step in path)
        {
            DateTimeOffset at = step == BookingAction.MarkNoShow ? start : setup;
            Assert.IsType<Success>(Apply(booking, step, at).Value);
        }

        Assert.Equal(status, booking.Status);
        return booking;
    }

    private static Outcome Apply(Booking booking, BookingAction action, DateTimeOffset now) =>
        action switch
        {
            BookingAction.Cancel => booking.Cancel(now),
            BookingAction.CheckIn => booking.CheckIn(now),
            BookingAction.StartConsultation => booking.StartConsultation(now),
            BookingAction.Complete => booking.Complete(now),
            BookingAction.MarkNoShow => booking.MarkNoShow(now),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown action."),
        };

    private static void AssertTransition(Booking booking, BookingAction action, int leadSeconds, DateTimeOffset now)
    {
        BookingStatus from = booking.Status;
        string? expectedError = null;
        if (action == BookingAction.Cancel && from == BookingStatus.Cancelled)
        {
            expectedError = "bookings.already-cancelled";
        }
        else if (!LegalMoves.ContainsKey((from, action)) || (action == BookingAction.MarkNoShow && leadSeconds > 0))
        {
            expectedError = "bookings.invalid-status-transition";
        }
        else if (action == BookingAction.Cancel && leadSeconds < MinimumNoticeSeconds)
        {
            expectedError = "bookings.cancellation-window-closed";
        }

        List<object?> before = SnapshotBooking(booking);
        DateTimeOffset? checkedIn = booking.CheckedInAtUtc;
        DateTimeOffset? started = booking.ConsultationStartedAtUtc;
        DateTimeOffset? completed = booking.CompletedAtUtc;
        DateTimeOffset? deleted = booking.DeletedAtUtc;

        Outcome outcome = Apply(booking, action, now);

        if (expectedError is not null)
        {
            Assert.Equal(expectedError, Assert.IsType<ConflictError>(outcome.Value).Code);
            Assert.Equal(before, SnapshotBooking(booking));
            return;
        }

        Assert.IsType<Success>(outcome.Value);
        Assert.Equal(LegalMoves[(from, action)], booking.Status);
        Assert.Equal(now, booking.UpdatedAtUtc);
        Assert.Equal(action == BookingAction.CheckIn ? now : checkedIn, booking.CheckedInAtUtc);
        Assert.Equal(action == BookingAction.StartConsultation ? now : started, booking.ConsultationStartedAtUtc);
        Assert.Equal(action == BookingAction.Complete ? now : completed, booking.CompletedAtUtc);
        Assert.Equal(action == BookingAction.Cancel ? now : deleted, booking.DeletedAtUtc);
        Assert.All(booking.LineItems, item => Assert.Equal(booking.DeletedAtUtc, item.DeletedAtUtc));
    }

    private static List<object?> SnapshotBooking(Booking booking) =>
    [
        booking.Status,
        booking.AppointmentStartUtc,
        booking.AppointmentEndUtc,
        booking.UpdatedAtUtc,
        booking.DeletedAtUtc,
        booking.CheckedInAtUtc,
        booking.ConsultationStartedAtUtc,
        booking.CompletedAtUtc,
        .. booking.LineItems.Select(i => (object?)(i.Price, i.LineItemType, i.UpdatedAtUtc, i.DeletedAtUtc)),
    ];

    // Valid week: every day closed or open strictly before close, starting the day order at `rotation`.
    private static List<OperatingWindow> BuildWeek((bool IsOpen, int OpenMinute, int Seed)[] shapes, int rotation)
    {
        List<OperatingWindow> week = [];
        for (int i = 0; i < DaysPerWeek; i++)
        {
            (bool isOpen, int openMinute, int seed) = shapes[i];
            DayOfWeek day = Days[(i + rotation) % DaysPerWeek];
            if (!isOpen)
            {
                week.Add(new OperatingWindow(day, null, null));
                continue;
            }

            // Maps seed 1..1439 onto close in (open, 1439] so open < close always holds.
            int closeMinute = openMinute + 1 + ((seed - 1) % (LastMinuteOfDay - openMinute));
            week.Add(new OperatingWindow(day, AtMinute(openMinute), AtMinute(closeMinute)));
        }

        return week;
    }

    private static TimeOnly AtMinute(int minuteOfDay) => new(minuteOfDay / 60, minuteOfDay % 60);

    private static List<(DayOfWeek Day, TimeOnly? Open, TimeOnly? Close)> SnapshotHours(Clinic clinic) =>
        [.. clinic.OperatingHours.OrderBy(h => h.DayOfWeek).Select(h => (h.DayOfWeek, h.OpenTime, h.CloseTime)),];
}
