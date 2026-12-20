using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

/// <summary>Represents a single priced line item belonging to a booking.</summary>
/// <param name="Price">Monetary price of the line item.</param>
/// <param name="LineItemType">Classification of the line item charge.</param>
public sealed record GetBookingLineItemDto(decimal Price, LineItemType LineItemType);
