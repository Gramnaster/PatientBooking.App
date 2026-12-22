using Microsoft.EntityFrameworkCore;

namespace PatientBooking.Api.Application.Abstractions.Persistence;

// Keeps provider-specific error inspection out of Application.
public interface IPersistenceErrorClassifier
{
    PersistenceConflictKind Classify(DbUpdateException exception);
}
