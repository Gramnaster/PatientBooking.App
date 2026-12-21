using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

// One PostgreSQL + Valkey pair shared by every passkey test class.
[CollectionDefinition(Name)]
public sealed class PasskeyEndpointCollection : ICollectionFixture<PasskeyEndpointTestFixture>
{
    public const string Name = "PasskeyEndpoints";
}
