namespace PatientBooking.Api.Application.Abstractions.Caching;

// Evicts every cached read of the public clinic catalog (HybridCache entries and output-cache responses).
// Implemented in the Api project because output caching is ASP.NET Core, which Application must not reference.
public interface IClinicCacheInvalidator
{
    // Call only after the write committed. Best-effort: a cache failure is logged and swallowed, so a
    // committed write is never masked and stale reads end at the entry TTL.
    ValueTask InvalidateAsync(int clinicId);
}
