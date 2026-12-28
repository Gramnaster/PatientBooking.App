using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.DeleteAccount;
using PatientBooking.Api.Application.Features.Auth.ExternalLogin;
using PatientBooking.Api.Application.Features.Auth.ForgotPassword;
using PatientBooking.Api.Application.Features.Auth.ListSessions;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Auth.Passkeys.Common;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLogin;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyRegisterOptions;
using PatientBooking.Api.Application.Features.Auth.Passkeys.RegisterPasskey;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Application.Features.Auth.ResendConfirmation;
using PatientBooking.Api.Application.Features.Auth.ResetPassword;
using PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;
using PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;
using PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CreateBooking;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;
using PatientBooking.Api.Application.Features.Clinics.Common;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;
using PatientBooking.Api.Application.Features.Employees.Common;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Application.Features.Employees.UpdateEmployee;
using PatientBooking.Api.Application.Features.Waitlist.AcceptWaitlistOffer;
using PatientBooking.Api.Application.Features.Waitlist.Common;
using PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;
using PatientBooking.Api.Application.Features.Waitlist.ListClinicWaitlist;
using PatientBooking.Api.Common.Enums;

namespace PatientBooking.Api.Json;

// Source-generated metadata for every DTO an endpoint binds or returns, so the hot paths skip reflection.
// Placed first in the JsonOptions resolver chain (ApiModule); the reflection resolver stays behind it for unlisted types.
// Options mirror the runtime ones: Web defaults plus string enums. Anything added here must also keep docs/openapi/v1.json unchanged.
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
// Request bodies
[JsonSerializable(typeof(ExternalLoginDto))]
[JsonSerializable(typeof(ForgotPasswordDto))]
[JsonSerializable(typeof(LoginUserDto))]
[JsonSerializable(typeof(PasskeyLoginDto))]
[JsonSerializable(typeof(PasskeyRegisterOptionsDto))]
[JsonSerializable(typeof(RegisterPasskeyDto))]
[JsonSerializable(typeof(RefreshTokenRequestDto))]
[JsonSerializable(typeof(RegisterUserDto))]
[JsonSerializable(typeof(ResendConfirmationDto))]
[JsonSerializable(typeof(ResetPasswordDto))]
[JsonSerializable(typeof(TwoFactorCodeDto))]
[JsonSerializable(typeof(TwoFactorDisableDto))]
[JsonSerializable(typeof(DeleteAccountDto))]
[JsonSerializable(typeof(CreateBookingDto))]
[JsonSerializable(typeof(CreateBookingForPatientDto))]
[JsonSerializable(typeof(CreateClinicDto))]
[JsonSerializable(typeof(UpdateClinicDto))]
[JsonSerializable(typeof(IReadOnlyList<UpdateClinicOperatingHoursDto>))]
[JsonSerializable(typeof(CreateEmployeeDto))]
[JsonSerializable(typeof(UpdateEmployeeDto))]
[JsonSerializable(typeof(JoinWaitlistDto))]
[JsonSerializable(typeof(AcceptWaitlistOfferDto))]
// Responses
[JsonSerializable(typeof(LoginResponseDto))]
[JsonSerializable(typeof(PasskeyChallengeResponseDto))]
[JsonSerializable(typeof(PasskeySummaryDto))]
[JsonSerializable(typeof(IReadOnlyList<PasskeySummaryDto>))]
[JsonSerializable(typeof(List<PasskeySummaryDto>))]
[JsonSerializable(typeof(RegisteredUserDto))]
[JsonSerializable(typeof(TwoFactorEnabledDto))]
[JsonSerializable(typeof(TwoFactorSetupDto))]
[JsonSerializable(typeof(IEnumerable<RefreshTokenSessionDto>))]
[JsonSerializable(typeof(List<RefreshTokenSessionDto>))]
[JsonSerializable(typeof(GetBookingDto))]
[JsonSerializable(typeof(IReadOnlyList<GetBookingDto>))]
[JsonSerializable(typeof(List<GetBookingDto>))]
[JsonSerializable(typeof(BookingLifecycleDto))]
[JsonSerializable(typeof(ClinicBoardDto))]
[JsonSerializable(typeof(ClinicBoardSlotDto))]
[JsonSerializable(typeof(ClinicAnalyticsDto))]
[JsonSerializable(typeof(ClinicAnalyticsDayDto))]
[JsonSerializable(typeof(BookingStatus))]
[JsonSerializable(typeof(GetClinicDto))]
[JsonSerializable(typeof(IReadOnlyList<GetClinicDto>))]
[JsonSerializable(typeof(List<GetClinicDto>))]
[JsonSerializable(typeof(IReadOnlyList<GetClinicOperatingHoursDto>))]
[JsonSerializable(typeof(List<GetClinicOperatingHoursDto>))]
[JsonSerializable(typeof(GetEmployeeDto))]
[JsonSerializable(typeof(IReadOnlyList<GetEmployeeDto>))]
[JsonSerializable(typeof(List<GetEmployeeDto>))]
[JsonSerializable(typeof(WaitlistEntryDto))]
[JsonSerializable(typeof(IReadOnlyList<WaitlistEntryDto>))]
[JsonSerializable(typeof(List<WaitlistEntryDto>))]
[JsonSerializable(typeof(ClinicWaitlistEntryDto))]
[JsonSerializable(typeof(IReadOnlyList<ClinicWaitlistEntryDto>))]
[JsonSerializable(typeof(List<ClinicWaitlistEntryDto>))]
[JsonSerializable(typeof(WaitlistStatus))]
// Error bodies
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(HttpValidationProblemDetails))]
internal sealed partial class ApiJsonSerializerContext : JsonSerializerContext;
