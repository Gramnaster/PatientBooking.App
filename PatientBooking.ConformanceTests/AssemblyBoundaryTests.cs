using Xunit;

namespace PatientBooking.ConformanceTests;

// Needs no containers: it keeps the suite a client of the API rather than a caller of its code.
public sealed class AssemblyBoundaryTests
{
    [Fact]
    public void ConformanceAssembly_References_NoOtherPatientBookingAssembly()
    {
        var assembly = typeof(AssemblyBoundaryTests).Assembly;

        IEnumerable<string?> referenced = assembly.GetReferencedAssemblies().Select(name => name.Name);
        IEnumerable<string> copied = Directory
            .EnumerateFiles(AppContext.BaseDirectory, "PatientBooking.*.dll")
            .Select(path => Path.GetFileNameWithoutExtension(path));

        Assert.DoesNotContain(referenced, name => name!.StartsWith("PatientBooking.", StringComparison.Ordinal));
        Assert.Equal([assembly.GetName().Name!], copied);
    }
}
