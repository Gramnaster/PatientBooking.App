namespace PatientBooking.Api.Endpoints;

// One per feature under Features/<Area>/. MapEndpoints() finds every implementation, so Program.cs lists no routes.
internal interface IEndpoint
{
    void Map(IEndpointRouteBuilder endpoints);
}
