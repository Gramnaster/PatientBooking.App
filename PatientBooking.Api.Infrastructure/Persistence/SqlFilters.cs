namespace PatientBooking.Api.Infrastructure.Persistence;

internal static class SqlFilters
{
    /// <summary>Joins the non-null predicates with AND under WHERE; predicates must be compile-time-fixed SQL fragments that use parameters, never user input or interpolated values.</summary>
    public static string Where(params string?[] filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        string[] present =
        [
            .. filters.Where(filter => !string.IsNullOrWhiteSpace(filter)).Select(filter => $"({filter})")
        ];
        return present.Length == 0 ? string.Empty : "WHERE " + string.Join(" AND ", present);
    }
}
