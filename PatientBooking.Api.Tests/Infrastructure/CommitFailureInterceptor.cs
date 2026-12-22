using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PatientBooking.Api.Tests.Infrastructure;

// While armed, every explicit transaction fails at commit and so rolls back.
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
        if (!Armed)
        {
            return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }

        Failures++;
        throw new InvalidOperationException("Injected commit failure.");
    }
}
