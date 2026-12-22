using Microsoft.AspNetCore.SignalR;

namespace PatientBooking.Api.Tests.Infrastructure;

// Lets a hub protocol parse a message whose only payload has one known type.
public sealed class SingleTypeInvocationBinder(Type payload) : IInvocationBinder
{
    public Type GetReturnType(string invocationId) => payload;

    public IReadOnlyList<Type> GetParameterTypes(string methodName) => [payload];

    public Type GetStreamItemType(string streamId) => payload;
}
