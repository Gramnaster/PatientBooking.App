using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// One PostgreSQL + Valkey pair shared by the clinic cache and snapshot test classes.
[CollectionDefinition(Name)]
public sealed class ClinicCacheCollection : ICollectionFixture<ClinicCacheTestFixture>
{
    public const string Name = "ClinicCache";
}
