using System.Threading.Channels;
using PatientBooking.Api.Application.Abstractions.Messaging;

namespace PatientBooking.Api.Infrastructure.Messaging;

public sealed class OutboxWakeUp : IOutboxWakeUp
{
    // One pending pulse is enough: whichever worker takes it drains everything committed before it ran.
    private readonly Channel<bool> _rabbitMq = CreatePulseChannel();
    private readonly Channel<bool> _kafka = CreatePulseChannel();

    public ChannelReader<bool> RabbitMqPulses => _rabbitMq.Reader;

    public ChannelReader<bool> KafkaPulses => _kafka.Reader;

    public void NotifyRabbitMq() => _rabbitMq.Writer.TryWrite(true);

    public void NotifyKafka() => _kafka.Writer.TryWrite(true);

    private static Channel<bool> CreatePulseChannel() =>
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
}
