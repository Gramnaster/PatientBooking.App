using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class SignalRClinicOpsCollection : ICollectionFixture<SignalRClinicOpsFixture>
{
    public const string Name = "SignalRClinicOps";
}
