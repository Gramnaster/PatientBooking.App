namespace PatientBooking.Api.Common.Results;

public sealed record NotFoundError(string Code, string Detail) : AppError(Code, Detail);
