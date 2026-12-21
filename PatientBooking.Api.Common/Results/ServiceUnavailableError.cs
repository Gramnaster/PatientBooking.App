namespace PatientBooking.Api.Common.Results;

public sealed record ServiceUnavailableError(string Code, string Detail) : AppError(Code, Detail);
