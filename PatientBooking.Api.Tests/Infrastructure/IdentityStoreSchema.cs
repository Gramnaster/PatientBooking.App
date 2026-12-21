using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace PatientBooking.Api.Tests.Infrastructure;

// Program.cs sets Stores.SchemaVersion = Version3; a context built outside the host must see it or its model drops AspNetUserPasskeys.
internal static class IdentityStoreSchema
{
    public static IServiceProvider ApplicationServices { get; } = BuildServices();

    private static ServiceProvider BuildServices() =>
        new ServiceCollection().Configure<IdentityOptions>(
            options => options.Stores.SchemaVersion = IdentitySchemaVersions.Version3
        ).BuildServiceProvider();
}
