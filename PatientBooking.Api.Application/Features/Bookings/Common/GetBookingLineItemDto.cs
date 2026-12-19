using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Application.Features.Bookings.Common;

public sealed record GetBookingLineItemDto(decimal Price, LineItemType LineItemType);
