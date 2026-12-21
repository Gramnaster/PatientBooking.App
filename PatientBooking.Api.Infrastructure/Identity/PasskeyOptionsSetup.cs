using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PatientBooking.Api.Common.Models.Config;

namespace PatientBooking.Api.Infrastructure.Identity;

// IdentityOptions has no Passkey property, so the relying party is configured here. Post-configure runs after Identity's own setup.
[SuppressMessage("Performance", "CA1812", Justification = "Activated by DI via InfrastructureModule.AddIdentityAdapters.")]
internal sealed class PasskeyOptionsSetup(
    IOptions<AppUrlSettings> appUrlSettings,
    IOptions<CorsSettings> corsSettings,
    IHostEnvironment environment
) : IPostConfigureOptions<IdentityPasskeyOptions>
{
    private const string DevelopmentServerDomain = "localhost";

    public void PostConfigure(string? name, IdentityPasskeyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var isDevelopment = environment.IsDevelopment();
        HashSet<string> allowedOrigins = new(StringComparer.Ordinal);
        var allowAnyLocalhostOrigin = false;

        if (Uri.TryCreate(appUrlSettings.Value.PublicBaseUrl, UriKind.Absolute, out var publicBaseUri))
        {
            options.ServerDomain = publicBaseUri.Host;
            AddConfiguredOrigin(allowedOrigins, appUrlSettings.Value.PublicBaseUrl, isDevelopment);
        }
        else if (isDevelopment)
        {
            options.ServerDomain = DevelopmentServerDomain;
            allowAnyLocalhostOrigin = true;
        }
        else
        {
            throw new InvalidOperationException("App:PublicBaseUrl is required to set the passkey relying party.");
        }

        foreach (var origin in corsSettings.Value.AllowedOrigins)
        {
            AddConfiguredOrigin(allowedOrigins, origin, isDevelopment);
        }

        options.UserVerificationRequirement = "required";
        options.ResidentKeyRequirement = "required";
        options.AuthenticatorTimeout = TimeSpan.FromSeconds(60);
        options.ValidateOrigin =
            context => ValueTask.FromResult(
                !context.CrossOrigin && IsAllowed(context.Origin, allowedOrigins, allowAnyLocalhostOrigin)
            );
    }

    // The browser-supplied origin is compared as-is: no trimming, no case folding, no trailing-slash tolerance.
    private static bool IsAllowed(string? origin, HashSet<string> allowedOrigins, bool allowAnyLocalhostOrigin)
    {
        if (string.IsNullOrEmpty(origin) || string.Equals(origin, "null", StringComparison.Ordinal))
        {
            return false;
        }

        if (allowedOrigins.Contains(origin))
        {
            return true;
        }

        return allowAnyLocalhostOrigin && TryNormalizeOrigin(
            origin,
            isDevelopment: true,
            out var normalized
        ) && string.Equals(normalized, origin, StringComparison.Ordinal) && Uri.TryCreate(
            normalized,
            UriKind.Absolute,
            out var uri
        ) && string.Equals(uri.Host, DevelopmentServerDomain, StringComparison.Ordinal);
    }

    private static void AddConfiguredOrigin(HashSet<string> allowedOrigins, string? configured, bool isDevelopment)
    {
        if (
            !string.IsNullOrWhiteSpace(configured) && TryNormalizeOrigin(
                configured.Trim(),
                isDevelopment,
                out var origin
            )
        )
        {
            allowedOrigins.Add(origin);
        }
    }

    // Authority-only origins: https anywhere, plus http on localhost in Development. Paths, queries, fragments, and userinfo are rejected.
    private static bool TryNormalizeOrigin(string value, bool isDevelopment, [NotNullWhen(true)] out string? origin)
    {
        origin = null;
        if (
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            !string.Equals(uri.AbsolutePath, "/", StringComparison.Ordinal)
        )
        {
            return false;
        }

        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal);
        var isLocalHttp = isDevelopment && string.Equals(
            uri.Scheme,
            Uri.UriSchemeHttp,
            StringComparison.Ordinal
        ) && string.Equals(uri.Host, DevelopmentServerDomain, StringComparison.Ordinal);
        if (!isHttps && !isLocalHttp)
        {
            return false;
        }

        origin = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }
}
