namespace PatientBooking.Api.Application.Abstractions.Messaging;

public enum WorkflowPublishResult
{
    Confirmed,

    // Nothing is known to be wrong with the message.
    BrokerUnavailable,

    // The broker nacked or returned this message.
    Rejected,
}
