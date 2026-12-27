using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PatientBooking.Api.Domain;

namespace PatientBooking.Api.Tests.Infrastructure;

// While armed, every transaction that carries a booking fails at commit and so rolls back.
public sealed class CommitFailureInterceptor : DbTransactionInterceptor
{
    public bool Armed { get; set; }

    public int Failures { get; private set; }

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction,
        TransactionEventData eventData,
        InterceptionResult result,
        CancellationToken cancellationToken = default
    )
    {
        // The host's outbox dispatchers commit through this interceptor too, and must not be failed or counted.
        if (!Armed || eventData.Context?.ChangeTracker.Entries<Booking>().Any() is not true)
        {
            return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }

        Failures++;
        throw new InvalidOperationException("Injected commit failure.");
    }
}
