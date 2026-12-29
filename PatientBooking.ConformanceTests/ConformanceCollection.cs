using Xunit;

namespace PatientBooking.ConformanceTests;

// One set of containers and one API process for every test that needs a host.
[CollectionDefinition(Name)]
public sealed class ConformanceCollection : ICollectionFixture<ConformanceFixture>
{
    public const string Name = "Conformance";
}
