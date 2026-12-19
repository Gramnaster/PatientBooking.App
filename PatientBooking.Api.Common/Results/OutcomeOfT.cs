namespace PatientBooking.Api.Common.Results;

// Result of an operation that produces a T. Switch over it; the compiler checks every case is handled.
public union Outcome<T>(Success<T>, AppError) : IEquatable<Outcome<T>>
{
    public static bool operator ==(Outcome<T> left, Outcome<T> right) => left.Equals(right);

    public static bool operator !=(Outcome<T> left, Outcome<T> right) => !left.Equals(right);

    public bool Equals(Outcome<T> other) => Equals(Value, other.Value);

    public override bool Equals(object? obj) => obj is Outcome<T> other && Equals(other);

    public override int GetHashCode() => Value?.GetHashCode() ?? 0;
}
