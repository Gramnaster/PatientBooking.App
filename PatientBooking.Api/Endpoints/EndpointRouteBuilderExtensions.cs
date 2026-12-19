namespace PatientBooking.Api.Endpoints;

internal static class EndpointRouteBuilderExtensions
{
    // Sorted by full name so route order and the OpenAPI document come out the same on every build.
    public static IEndpointRouteBuilder MapEndpoints(this IEndpointRouteBuilder endpoints)
    {
        IEnumerable<Type> endpointTypes = typeof(IEndpoint)
            .Assembly
            .GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IEndpoint).IsAssignableFrom(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal);

        foreach (Type endpointType in endpointTypes)
        {
            var endpoint = (IEndpoint)Activator.CreateInstance(endpointType)!;
            endpoint.Map(endpoints);
        }

        return endpoints;
    }
}
