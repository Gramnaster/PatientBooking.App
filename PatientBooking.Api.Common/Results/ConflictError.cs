namespace PatientBooking.Api.Common.Results;

public sealed record ConflictError(string Code, string Detail) : AppError(Code, Detail);
