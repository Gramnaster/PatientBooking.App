using PatientBooking.Api.Common.Enums;
using PatientBooking.Api.Common.Results;
using PatientBooking.Api.Domain;
using Xunit;

namespace PatientBooking.Api.Tests.Domain;

public sealed class BookingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_FirstTimeAtClinic_AddsStandardFeeAndSurcharge()
    {
        Booking booking = CreateBooking(Now.AddDays(1), isFirstTime: true);

        Assert.Collection(
            booking.LineItems,
            item => Assert.Equal((75.00m, LineItemType.Standard), (item.Price, item.LineItemType)),
            item => Assert.Equal((20.00m, LineItemType.FirstTime), (item.Price, item.LineItemType))
        );
        Assert.All(booking.LineItems, item => Assert.Equal(Now, item.CreatedAtUtc));
    }

    [Fact]
    public void Create_ReturningPatient_AddsStandardFeeOnly()
    {
        Booking booking = CreateBooking(Now.AddDays(1), isFirstTime: false);

        BookingLineItem item = Assert.Single(booking.LineItems);
        Assert.Equal((75.00m, LineItemType.Standard), (item.Price, item.LineItemType));
    }

    [Fact]
    public void Create_LateUtcStart_StampsUtcAppointmentDateAndCreationTime()
    {
        DateTimeOffset start = new(2026, 12, 24, 23, 30, 0, TimeSpan.Zero);

        Booking booking = CreateBooking(start, isFirstTime: false);

        Assert.Equal(new DateOnly(2026, 12, 24), booking.AppointmentDateUtc);
        Assert.Equal(Now, booking.CreatedAtUtc);
        Assert.Null(booking.DeletedAtUtc);
    }

    [Fact]
    public void Cancel_ExactlySixHoursAhead_SoftDeletesBookingAndEveryLineItem()
    {
        Booking booking = CreateBooking(Now.AddHours(6), isFirstTime: true);

        Outcome outcome = booking.Cancel(Now);

        Assert.IsType<Success>(outcome.Value);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Equal((Now, Now), (booking.DeletedAtUtc, booking.UpdatedAtUtc));
        Assert.All(booking.LineItems, item => Assert.Equal((Now, Now), (item.DeletedAtUtc, item.UpdatedAtUtc)));
    }

    [Fact]
    public void Cancel_InsideCutoffWindow_ReturnsConflictAndLeavesBookingActive()
    {
        Booking booking = CreateBooking(Now.AddHours(6).AddTicks(-1), isFirstTime: true);

        Outcome outcome = booking.Cancel(Now);

        ConflictError error = Assert.IsType<ConflictError>(outcome.Value);
        Assert.Equal("bookings.cancellation-window-closed", error.Code);
        Assert.Null(booking.DeletedAtUtc);
        Assert.All(booking.LineItems, item => Assert.Null(item.DeletedAtUtc));
    }

    [Fact]
    public void Cancel_AppointmentAlreadyStarted_ReturnsConflict()
    {
        Booking booking = CreateBooking(Now.AddHours(-1), isFirstTime: false);

        Outcome outcome = booking.Cancel(Now);

        Assert.Equal("bookings.cancellation-window-closed", Assert.IsType<ConflictError>(outcome.Value).Code);
    }

    [Fact]
    public void Cancel_AlreadyCancelled_ReturnsConflictAndKeepsFirstCancellationTime()
    {
        Booking booking = CreateBooking(Now.AddDays(2), isFirstTime: false);
        booking.Cancel(Now);

        Outcome outcome = booking.Cancel(Now.AddHours(1));

        Assert.Equal("bookings.already-cancelled", Assert.IsType<ConflictError>(outcome.Value).Code);
        Assert.Equal(Now, booking.DeletedAtUtc);
    }

    [Fact]
    public void Create_NewBooking_IsScheduledWithDefaultDurationAndNoVisitTimestamps()
    {
        Booking booking = CreateBooking(Now.AddDays(1), isFirstTime: false);

        Assert.Equal(BookingStatus.Scheduled, booking.Status);
        Assert.Equal(Now.AddDays(1).AddMinutes(30), booking.AppointmentEndUtc);
        Assert.Null(booking.CheckedInAtUtc);
        Assert.Null(booking.ConsultationStartedAtUtc);
        Assert.Null(booking.CompletedAtUtc);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(45)]
    [InlineData(120)]
    public void Create_ValidDuration_SetsAppointmentEnd(int durationMinutes)
    {
        Booking booking = Booking.Create(1, 2, "A001", Now.AddDays(1), "key-1", false, Now, durationMinutes);

        Assert.Null(Booking.ValidateDuration(durationMinutes));
        Assert.Equal(Now.AddDays(1).AddMinutes(durationMinutes), booking.AppointmentEndUtc);
    }

    [Theory]
    [InlineData(-15)]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(135)]
    public void Create_InvalidDuration_Throws(int durationMinutes)
    {
        Assert.Equal("bookings.invalid-duration", Booking.ValidateDuration(durationMinutes)?.Code);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Booking.Create(1, 2, "A001", Now.AddDays(1), "key-1", false, Now, durationMinutes)
        );
    }

    [Fact]
    public void Visit_CheckInStartComplete_StampsEachStep()
    {
        Booking booking = CreateBooking(Now.AddHours(1), isFirstTime: false);

        Assert.IsType<Success>(booking.CheckIn(Now).Value);
        Assert.Equal((BookingStatus.CheckedIn, Now), (booking.Status, booking.UpdatedAtUtc));
        Assert.IsType<Success>(booking.StartConsultation(Now.AddMinutes(1)).Value);
        Assert.Equal((BookingStatus.InConsultation, Now.AddMinutes(1)), (booking.Status, booking.UpdatedAtUtc));
        Assert.IsType<Success>(booking.Complete(Now.AddMinutes(2)).Value);

        Assert.Equal((BookingStatus.Completed, Now.AddMinutes(2)), (booking.Status, booking.UpdatedAtUtc));
        Assert.Equal(Now, booking.CheckedInAtUtc);
        Assert.Equal(Now.AddMinutes(1), booking.ConsultationStartedAtUtc);
        Assert.Equal(Now.AddMinutes(2), booking.CompletedAtUtc);
        Assert.Null(booking.DeletedAtUtc);
    }

    [Fact]
    public void MarkNoShow_OneTickBeforeStart_ReturnsConflictAndStaysScheduled()
    {
        Booking booking = CreateBooking(Now, isFirstTime: false);

        Outcome outcome = booking.MarkNoShow(Now.AddTicks(-1));

        Assert.Equal("bookings.invalid-status-transition", Assert.IsType<ConflictError>(outcome.Value).Code);
        Assert.Equal(BookingStatus.Scheduled, booking.Status);
        Assert.Null(booking.UpdatedAtUtc);
    }

    [Fact]
    public void MarkNoShow_ExactlyAtStart_SucceedsWithoutSoftDeleting()
    {
        Booking booking = CreateBooking(Now, isFirstTime: false);

        Outcome outcome = booking.MarkNoShow(Now);

        Assert.IsType<Success>(outcome.Value);
        Assert.Equal((BookingStatus.NoShow, Now), (booking.Status, booking.UpdatedAtUtc));
        Assert.Null(booking.DeletedAtUtc);
        Assert.All(booking.LineItems, item => Assert.Null(item.DeletedAtUtc));
    }

    [Fact]
    public void CheckIn_CancelledBooking_ReturnsConflict()
    {
        Booking booking = CreateBooking(Now.AddDays(1), isFirstTime: false);
        booking.Cancel(Now);

        Outcome outcome = booking.CheckIn(Now.AddHours(1));

        Assert.Equal("bookings.invalid-status-transition", Assert.IsType<ConflictError>(outcome.Value).Code);
        Assert.Equal(BookingStatus.Cancelled, booking.Status);
        Assert.Null(booking.CheckedInAtUtc);
    }

    [Fact]
    public void Cancel_CancelledBookingInsideWindow_ReportsAlreadyCancelledFirst()
    {
        Booking booking = CreateBooking(Now.AddDays(1), isFirstTime: false);
        booking.Cancel(Now);

        Outcome outcome = booking.Cancel(Now.AddDays(1));

        Assert.Equal("bookings.already-cancelled", Assert.IsType<ConflictError>(outcome.Value).Code);
    }

    [Fact]
    public void Cancel_CheckedInBookingInsideWindow_ReportsInvalidTransitionBeforeWindow()
    {
        Booking booking = CreateBooking(Now.AddHours(1), isFirstTime: false);
        booking.CheckIn(Now);

        Outcome outcome = booking.Cancel(Now);

        Assert.Equal("bookings.invalid-status-transition", Assert.IsType<ConflictError>(outcome.Value).Code);
        Assert.Equal(BookingStatus.CheckedIn, booking.Status);
        Assert.Null(booking.DeletedAtUtc);
    }

    [Fact]
    public void Transition_SoftDeletedButStillScheduled_IsAlwaysRejected()
    {
        Booking booking = CreateBooking(Now, isFirstTime: false);

        // CK_Bookings_CancelledIffDeleted means this state can no longer be stored. This guards the entity itself.
        typeof(Booking).GetProperty(nameof(Booking.DeletedAtUtc))!.SetValue(booking, Now);

        Assert.Equal("bookings.already-cancelled", Assert.IsType<ConflictError>(booking.Cancel(Now).Value).Code);
        Assert.Equal(
            "bookings.invalid-status-transition",
            Assert.IsType<ConflictError>(booking.CheckIn(Now).Value).Code
        );
        Assert.Equal(
            "bookings.invalid-status-transition",
            Assert.IsType<ConflictError>(booking.MarkNoShow(Now).Value).Code
        );
        Assert.Equal(BookingStatus.Scheduled, booking.Status);
    }

    private static Booking CreateBooking(DateTimeOffset appointmentStartUtc, bool isFirstTime) =>
        Booking.Create(
            clinicId: 1,
            patientId: 2,
            bookingNumber: "A001",
            appointmentStartUtc,
            idempotencyKey: "key-1",
            isFirstTime,
            Now
        );
}
