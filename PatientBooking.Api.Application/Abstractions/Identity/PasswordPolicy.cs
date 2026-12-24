namespace PatientBooking.Api.Application.Abstractions.Identity;

// NIST SP 800-63-4: length over composition rules. Identity options, validators, and DTO annotations all read these.
public static class PasswordPolicy
{
    public const int MinimumLength = 15;
    public const int MaximumLength = 128;

    // Each code point is at most two UTF-16 units, so this caps payload size without rejecting valid astral passwords.
    public const int MaximumUtf16Length = MaximumLength * 2;

    public const string TooShortMessage = "Password must be at least 15 characters long.";
    public const string TooLongMessage = "Password must be at most 128 characters long.";
    public const string BreachedMessage =
        "This password is on a public list of leaked passwords, so it's easy to guess. Try a different one, such as several unrelated words.";

    // NIST SP 800-63-4 counts Unicode code points, not UTF-16 units.
    public static int CountCodePoints(string password)
    {
        // Each valid surrogate pair is one code point; a lone surrogate counts as one, like Rune enumeration.
        var pairs = 0;
        for (var i = 1; i < password.Length; i++)
        {
            if (char.IsLowSurrogate(password[i]) && char.IsHighSurrogate(password[i - 1]))
            {
                pairs++;
            }
        }

        return password.Length - pairs;
    }

    public static bool IsAtLeastMinimumLength(string password) => CountCodePoints(password) >= MinimumLength;

    public static bool IsWithinMaximumLength(string password) => CountCodePoints(password) <= MaximumLength;
}
