namespace PatientBooking.Api.Application.Abstractions.Identity;

public sealed record PasskeyChallengeLookup(PasskeyChallengeStatus Status, PasskeyChallenge? Challenge);
