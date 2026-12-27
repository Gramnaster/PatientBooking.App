using Xunit;

namespace PatientBooking.Api.Tests.Infrastructure;

[CollectionDefinition(Name)]
public sealed class KafkaCollection : ICollectionFixture<KafkaTestFixture>
{
    public const string Name = "Kafka";
}
