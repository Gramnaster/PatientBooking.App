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
