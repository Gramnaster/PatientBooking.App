using System;
using System.Collections.Generic;
using System.Text;

namespace PatientBooking.Api.Application.Features.Auth.DeleteAccount;

/// <summary>Request payload for deleting the authenticated user's account.</summary>
public sealed class DeleteAccountDto
{
    /// <summary>Account password (required for password-based accounts; optional for external-only accounts).</summary>
    public string? Password { get; set; }
}
