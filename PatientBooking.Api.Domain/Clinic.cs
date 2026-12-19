using System.ComponentModel.DataAnnotations.Schema;
using PatientBooking.Api.Common.Results;

namespace PatientBooking.Api.Domain;

public class Clinic(string name, string address)
{
    private const int DaysPerWeek = 7;

    public int Id { get; init; }
    public string Name { get; private set; } = name;
    public string Address { get; private set; } = address;

    [NotMapped]
    public int EmployeeCount { get; set; }
    public ICollection<Employee> Employees { get; } = [];
    public ICollection<Patient> Patients { get; } = [];
    public ICollection<ClinicOperatingHours> OperatingHours { get; } = [];

    public DateTimeOffset? CreatedAtUtc { get; init; }
    public DateTimeOffset? UpdatedAtUtc { get; private set; }
    public DateTimeOffset? DeletedAtUtc { get; private set; }

    // A fresh clinic opens Monday to Saturday, 06:00 to 22:00, and stays closed on Sunday.
    public static Clinic Create(string name, string address, DateTimeOffset now)
    {
        Clinic clinic = new(name, address) { CreatedAtUtc = now };
        foreach (DayOfWeek day in Enum.GetValues<DayOfWeek>())
        {
            bool isOpen = day is not DayOfWeek.Sunday;
            clinic.OperatingHours.Add(
                new ClinicOperatingHours(day, isOpen ? new TimeOnly(6, 0) : null, isOpen ? new TimeOnly(22, 0) : null)
            );
        }

        return clinic;
    }

    public void UpdateDetails(string name, string address, DateTimeOffset now)
    {
        Name = name;
        Address = address;
        UpdatedAtUtc = now;
    }

    public void SoftDelete(DateTimeOffset now)
    {
        UpdatedAtUtc = now;
        DeletedAtUtc = now;
    }

    // Replaces the whole week: exactly one valid window per day, applied only when all seven pass.
    public Outcome ReplaceOperatingHours(IReadOnlyList<OperatingWindow> week)
    {
        if (week.Count != DaysPerWeek || week.Select(w => w.DayOfWeek).Distinct().Count() != DaysPerWeek)
        {
            return ClinicErrors.IncompleteWeek;
        }

        foreach (OperatingWindow window in week)
        {
            if (ClinicOperatingHours.Validate(window) is { } error)
            {
                return error;
            }
        }

        foreach (ClinicOperatingHours existing in OperatingHours)
        {
            existing.SetWindow(week.First(w => w.DayOfWeek == existing.DayOfWeek));
        }

        return Success.Instance;
    }
}
