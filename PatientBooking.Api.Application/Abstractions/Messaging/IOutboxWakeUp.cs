namespace PatientBooking.Api.Application.Abstractions.Messaging;

// Call only after the commit returns. A dispatcher woken earlier cannot see the row yet.
public interface IOutboxWakeUp
{
    void NotifyRabbitMq();

    void NotifyKafka();
}
