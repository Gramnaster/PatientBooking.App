using Microsoft.AspNetCore.Http.Metadata;

namespace PatientBooking.Api.Endpoints;

// Replaces the inferred metadata, whose JSON-only list makes routing answer 415 to an empty body labelled otherwise.
// Binding still answers 415 to a non-empty body that is not JSON.
internal sealed class OptionalBodyMetadata(Type requestType) : IAcceptsMetadata
{
    public IReadOnlyList<string> ContentTypes => [];

    public Type RequestType => requestType;

    public bool IsOptional => true;
}
