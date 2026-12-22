using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using PatientBooking.Api.Application.Abstractions.Realtime;
using PatientBooking.Api.Common.Models.Config;
using PatientBooking.Api.Identity;
using PatientBooking.Api.Infrastructure.Persistence;

namespace PatientBooking.Api.Realtime;

internal static class RealtimeModule
{
    public const string HubPath = "/hubs/clinic-ops";

    // Build-time OpenAPI and --migrate still resolve both ports, but start no background service.
    public static IServiceCollection AddRealtime(
        this IServiceCollection services,
        bool isBuildTimeOpenApi,
        bool migrateOnly
    )
    {
        // JSON clients see string enums, as on the REST routes.
        services
            .AddSignalR()
            .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()))
            .AddMessagePackProtocol();

        services.AddSingleton<IUserIdProvider, SubUserIdProvider>();
        services.AddSingleton<UserConnectionRegistry>();
        services.AddSingleton<ClinicBoardInvalidationBus>();
        services.AddSingleton<RealtimeDispatchQueue>();
        services.AddSingleton<ValkeyRealtimeBackplaneChannel>();
        services.AddSingleton<IClinicOperationsNotifier, ChannelClinicOperationsNotifier>();
        services.AddSingleton<IUserConnectionRevoker, UserConnectionRevoker>();

        if (!isBuildTimeOpenApi && !migrateOnly)
        {
            services.AddHostedService(provider => provider.GetRequiredService<ValkeyRealtimeBackplaneChannel>());
            services.AddHostedService<RealtimeDispatchService>();
        }

        return services;
    }

    public static WebApplication MapClinicOperationsHub(this WebApplication app)
    {
        var tokenMinutes = app.Configuration.GetValue<int>($"JwtSettings:{nameof(JwtSettings.DurationInMinutes)}");

        app
            .MapHub<ClinicOperationsHub>(HubPath, options =>
            {
                options.CloseOnAuthenticationExpiration = true;
                options.EnableAuthenticationRefresh = true;
                options.OnAuthenticationRefresh = AcceptRefreshAsync;
                options.AllowStatefulReconnects = true;
                if (tokenMinutes > 0)
                {
                    options.MaximumAuthenticationExpiration = TimeSpan.FromMinutes(tokenMinutes);
                }
            })
            .RequireCors(ApiModule.SignalRCorsPolicyName)
            .RequireAuthorization();

        return app;
    }

    // A refresh may extend the same live account only; it never swaps the connection to another user.
    private static async Task<bool> AcceptRefreshAsync(AuthenticationRefreshContext context)
    {
        var previous = context.PreviousUser.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        var next = context.NewUser.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        if (string.IsNullOrEmpty(previous) || !string.Equals(previous, next, StringComparison.Ordinal))
        {
            return false;
        }

        var services = context.HttpContext.RequestServices;
        return await ActiveAccount.Query(
            services.GetRequiredService<PatientBookingDbContext>(),
            previous,
            services.GetRequiredService<TimeProvider>().GetUtcNow()
        ).AnyAsync(context.HttpContext.RequestAborted);
    }
}
