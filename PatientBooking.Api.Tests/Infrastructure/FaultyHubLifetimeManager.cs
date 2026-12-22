using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace PatientBooking.Api.Tests.Infrastructure;

public sealed class FaultyHubLifetimeManager<THub>(
    HubFault fault,
    ILogger<DefaultHubLifetimeManager<THub>> logger
) : DefaultHubLifetimeManager<THub>(logger) where THub : Hub
{
    public override Task SendGroupsAsync(
        IReadOnlyList<string> groupNames,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default
    ) => fault.SendAsync();

    public override Task SendUserAsync(
        string userId,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default
    ) => fault.GroupsOnly ? base.SendUserAsync(userId, methodName, args, cancellationToken) : fault.SendAsync();
}
