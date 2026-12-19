namespace PatientBooking.Api.Common.Results;

// Result of an operation with no value. Switch over it; the compiler checks every case is handled.
public union Outcome(Success, AppError) : IEquatable<Outcome>
{
    public static bool operator ==(Outcome left, Outcome right) => left.Equals(right);

    public static bool operator !=(Outcome left, Outcome right) => !left.Equals(right);

    public bool Equals(Outcome other) => Equals(Value, other.Value);

    public override bool Equals(object? obj) => obj is Outcome other && Equals(other);

    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
}
