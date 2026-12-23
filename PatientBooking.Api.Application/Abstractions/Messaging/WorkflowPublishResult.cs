namespace PatientBooking.Api.Application.Abstractions.Messaging;

public enum WorkflowPublishResult
{
    Confirmed,

    // Nothing is known to be wrong with the message.
    BrokerUnavailable,

    // The broker answered with basic.nack, for example on a full queue. It says nothing lasting about the message.
    Nacked,

    // The broker returned this message as unroutable.
    Rejected,
}
