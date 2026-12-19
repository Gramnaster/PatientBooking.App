using System;
using System.Collections.Generic;
using System.Text;
using PatientBooking.Api.Application.DTOs.Booking;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Application.Contracts;

public interface IBookingService
{
    Task<Outcome<GetBookingDto>> CreateBookingAsync(CreateBookingDto dto, string idempotencyKey, CancellationToken ct);
    Task<Outcome<GetBookingDto>> GetByIdAsync(int id, CancellationToken ct);
    Task<Outcome<IReadOnlyList<GetBookingDto>>> GetMyBookingsAsync(CancellationToken ct);
    Task<Outcome> CancelBookingAsync(int id, CancellationToken ct);

    // Employee only below
    Task<Outcome<GetBookingDto>> CreateForClinicAsync(
        int clinicId,
        CreateBookingForPatientDto dto,
        string idempotencyKey,
        CancellationToken ct
    );

    Task<Outcome<GetBookingDto>> GetByIdForClinicAsync(int clinicId, int bookingId, CancellationToken ct);
    Task<Outcome<IReadOnlyList<GetBookingDto>>> ListBookingsByClinicAsync(int clinicId, CancellationToken ct);
    Task<Outcome> CancelForClinicAsync(int clinicId, int bookingId, CancellationToken ct);
}
