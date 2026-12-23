namespace PatientBooking.Api.Application.Features.Waitlist.Common;

internal static class WaitlistInbox
{
    // Stored in every inbox row, so renaming it would let old messages run again.
    public const string ConsumerName = "waitlist-matching";
}
