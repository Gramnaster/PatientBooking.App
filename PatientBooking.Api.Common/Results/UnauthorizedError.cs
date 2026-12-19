namespace PatientBooking.Api.Common.Results;

public sealed record UnauthorizedError(string Code, string Detail) : AppError(Code, Detail);
