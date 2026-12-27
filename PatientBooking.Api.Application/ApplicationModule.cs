using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using PatientBooking.Api.Application.Features.Analytics.GetClinicAnalytics;
using PatientBooking.Api.Application.Features.Auth.Common;
using PatientBooking.Api.Application.Features.Auth.ConfirmEmail;
using PatientBooking.Api.Application.Features.Auth.DeleteAccount;
using PatientBooking.Api.Application.Features.Auth.DeleteUser;
using PatientBooking.Api.Application.Features.Auth.ExternalLogin;
using PatientBooking.Api.Application.Features.Auth.ForgotPassword;
using PatientBooking.Api.Application.Features.Auth.ListSessions;
using PatientBooking.Api.Application.Features.Auth.Login;
using PatientBooking.Api.Application.Features.Auth.Logout;
using PatientBooking.Api.Application.Features.Auth.Passkeys.DeletePasskey;
using PatientBooking.Api.Application.Features.Auth.Passkeys.ListPasskeys;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLogin;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyLoginOptions;
using PatientBooking.Api.Application.Features.Auth.Passkeys.PasskeyRegisterOptions;
using PatientBooking.Api.Application.Features.Auth.Passkeys.RegisterPasskey;
using PatientBooking.Api.Application.Features.Auth.RefreshSession;
using PatientBooking.Api.Application.Features.Auth.Register;
using PatientBooking.Api.Application.Features.Auth.ResendConfirmation;
using PatientBooking.Api.Application.Features.Auth.ResetPassword;
using PatientBooking.Api.Application.Features.Auth.RevokeSession;
using PatientBooking.Api.Application.Features.Auth.TwoFactorDisable;
using PatientBooking.Api.Application.Features.Auth.TwoFactorEnable;
using PatientBooking.Api.Application.Features.Auth.TwoFactorLogin;
using PatientBooking.Api.Application.Features.Auth.TwoFactorSetup;
using PatientBooking.Api.Application.Features.Bookings.CancelBooking;
using PatientBooking.Api.Application.Features.Bookings.CancelClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.CheckInBooking;
using PatientBooking.Api.Application.Features.Bookings.Common;
using PatientBooking.Api.Application.Features.Bookings.CompleteBooking;
using PatientBooking.Api.Application.Features.Bookings.CreateBooking;
using PatientBooking.Api.Application.Features.Bookings.CreateClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.GetBooking;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBoard;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBooking;
using PatientBooking.Api.Application.Features.Bookings.GetClinicBookings;
using PatientBooking.Api.Application.Features.Bookings.GetMyBookings;
using PatientBooking.Api.Application.Features.Bookings.MarkNoShow;
using PatientBooking.Api.Application.Features.Bookings.StartConsultation;
using PatientBooking.Api.Application.Features.Clinics.CreateClinic;
using PatientBooking.Api.Application.Features.Clinics.DeleteClinic;
using PatientBooking.Api.Application.Features.Clinics.GetClinic;
using PatientBooking.Api.Application.Features.Clinics.GetOperatingHours;
using PatientBooking.Api.Application.Features.Clinics.ListClinics;
using PatientBooking.Api.Application.Features.Clinics.UpdateClinic;
using PatientBooking.Api.Application.Features.Clinics.UpdateOperatingHours;
using PatientBooking.Api.Application.Features.Employees.CreateEmployee;
using PatientBooking.Api.Application.Features.Employees.DeleteEmployee;
using PatientBooking.Api.Application.Features.Employees.GetEmployee;
using PatientBooking.Api.Application.Features.Employees.ListEmployees;
using PatientBooking.Api.Application.Features.Employees.UpdateEmployee;
using PatientBooking.Api.Application.Features.Waitlist.AcceptWaitlistOffer;
using PatientBooking.Api.Application.Features.Waitlist.ExpireWaitlistOffer;
using PatientBooking.Api.Application.Features.Waitlist.JoinWaitlist;
using PatientBooking.Api.Application.Features.Waitlist.LeaveWaitlist;
using PatientBooking.Api.Application.Features.Waitlist.ListClinicWaitlist;
using PatientBooking.Api.Application.Features.Waitlist.ListMyWaitlist;
using PatientBooking.Api.Application.Features.Waitlist.MatchOpenSlot;

namespace PatientBooking.Api.Application;

// Registers every slice handler explicitly (no MediatR, no assembly scan) plus all validators.
// Everything is scoped because handlers share the request's DbContext and UserManager.
public static class ApplicationModule
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        AddAuth(services);
        AddBookings(services);
        AddClinics(services);
        AddEmployees(services);
        AddWaitlist(services);
        AddAnalytics(services);

        // One call registers every IValidator<T> in this assembly; ValidationFilter resolves them.
        services.AddValidatorsFromAssemblyContaining(typeof(ApplicationModule));

        return services;
    }

    private static void AddAuth(IServiceCollection services)
    {
        services.AddScoped<TokenIssuer>();
        services.AddScoped<RefreshTokenRevoker>();
        services.AddScoped<AccountDeletion>();
        services.AddScoped<ConfirmationLinkBuilder>();

        services.AddScoped<RegisterHandler>();
        services.AddScoped<LoginHandler>();
        services.AddScoped<ConfirmEmailHandler>();
        services.AddScoped<ResendConfirmationHandler>();
        services.AddScoped<ForgotPasswordHandler>();
        services.AddScoped<ResetPasswordHandler>();
        services.AddScoped<RefreshSessionHandler>();
        services.AddScoped<LogoutHandler>();
        services.AddScoped<ListSessionsHandler>();
        services.AddScoped<RevokeSessionHandler>();
        services.AddScoped<TwoFactorSetupHandler>();
        services.AddScoped<TwoFactorEnableHandler>();
        services.AddScoped<TwoFactorDisableHandler>();
        services.AddScoped<TwoFactorLoginHandler>();
        services.AddScoped<ExternalLoginHandler>();
        services.AddScoped<DeleteAccountHandler>();
        services.AddScoped<DeleteUserHandler>();

        services.AddScoped<PasskeyRegisterOptionsHandler>();
        services.AddScoped<RegisterPasskeyHandler>();
        services.AddScoped<ListPasskeysHandler>();
        services.AddScoped<DeletePasskeyHandler>();
        services.AddScoped<PasskeyLoginOptionsHandler>();
        services.AddScoped<PasskeyLoginHandler>();
    }

    private static void AddBookings(IServiceCollection services)
    {
        services.AddScoped<CurrentPatientLookup>();
        services.AddScoped<BookingPlacement>();
        services.AddScoped<BookingCancellation>();
        services.AddScoped<BookingRealtimePublisher>();
        services.AddScoped<BookingTransition>();

        services.AddScoped<CheckInBookingHandler>();
        services.AddScoped<StartConsultationHandler>();
        services.AddScoped<CompleteBookingHandler>();
        services.AddScoped<MarkNoShowHandler>();
        services.AddScoped<GetClinicBoardHandler>();

        services.AddScoped<GetMyBookingsHandler>();
        services.AddScoped<GetBookingHandler>();
        services.AddScoped<CreateBookingHandler>();
        services.AddScoped<CancelBookingHandler>();
        services.AddScoped<GetClinicBookingsHandler>();
        services.AddScoped<GetClinicBookingHandler>();
        services.AddScoped<CreateClinicBookingHandler>();
        services.AddScoped<CancelClinicBookingHandler>();
    }

    private static void AddClinics(IServiceCollection services)
    {
        services.AddScoped<ListClinicsHandler>();
        services.AddScoped<GetClinicHandler>();
        services.AddScoped<CreateClinicHandler>();
        services.AddScoped<UpdateClinicHandler>();
        services.AddScoped<DeleteClinicHandler>();
        services.AddScoped<GetOperatingHoursHandler>();
        services.AddScoped<UpdateOperatingHoursHandler>();
    }

    private static void AddAnalytics(IServiceCollection services) => services.AddScoped<GetClinicAnalyticsHandler>();

    private static void AddEmployees(IServiceCollection services)
    {
        services.AddScoped<ListEmployeesHandler>();
        services.AddScoped<GetEmployeeHandler>();
        services.AddScoped<CreateEmployeeHandler>();
        services.AddScoped<UpdateEmployeeHandler>();
        services.AddScoped<DeleteEmployeeHandler>();
    }

    private static void AddWaitlist(IServiceCollection services)
    {
        services.AddScoped<JoinWaitlistHandler>();
        services.AddScoped<LeaveWaitlistHandler>();
        services.AddScoped<AcceptWaitlistOfferHandler>();
        services.AddScoped<ListMyWaitlistHandler>();
        services.AddScoped<ListClinicWaitlistHandler>();
        services.AddScoped<MatchOpenSlotHandler>();
        services.AddScoped<ExpireWaitlistOfferHandler>();
    }
}
