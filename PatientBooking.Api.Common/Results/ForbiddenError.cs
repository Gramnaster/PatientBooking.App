namespace PatientBooking.Api.Common.Results;

public sealed record ForbiddenError(string Code, string Detail) : AppError(Code, Detail);
