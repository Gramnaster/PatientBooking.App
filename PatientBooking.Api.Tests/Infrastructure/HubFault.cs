namespace PatientBooking.Api.Tests.Infrastructure;

// How a faulty hub send behaves: it throws, or it hangs until released.
public sealed class HubFault(bool throws, bool groupsOnly = false)
{
    private readonly TaskCompletionSource hit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Leaves sends addressed to a user working, to show one destination cannot take down another.
    public bool GroupsOnly => groupsOnly;

    public Task Hit => hit.Task;

    public Task SendAsync()
    {
        hit.TrySetResult();
        return throws ? Task.FromException(new InvalidOperationException("Injected hub failure.")) : release.Task;
    }

    public void Release() => release.TrySetResult();
}
