using System;
using System.Collections.Generic;
using System.Text;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

internal static class BookingProjections
{
    public static IQueryable<GetBookingDto> ProjectToGetBookingDto(this IQueryable<Booking> query) =>
        query.Select(
            b => new GetBookingDto(
                b.Id,
                b.BookingNumber,
                b.AppointmentStartUtc,
                b.LineItems.Select(l => new GetBookingLineItemDto(l.Price, l.LineItemType)).ToList(),
                b.LineItems.Sum(l => l.Price),
                b.Patient!.MedicalRecordNumber ?? string.Empty,
                b.PatientId,
                FormatPatientName(b.Patient!.User!.LastName, b.Patient.User.FirstName),
                b.Clinic!.Name
            )
            { AppointmentEndUtc = b.AppointmentEndUtc, Status = b.Status }
        );

    // Run after materialization so EF decrypts each column before combining the names.
    private static string FormatPatientName(string lastName, string firstName) => $"{lastName}, {firstName}";
}
