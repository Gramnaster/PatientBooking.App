namespace PatientBooking.Api.Common.Results;

// Success case of the value-less Outcome.
public sealed record Success
{
    private Success()
    { }

    public static Success Instance { get; } = new();
}
