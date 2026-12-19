namespace PatientBooking.Api.Common.Results;

public sealed record BadRequestError(string Code, string Detail) : AppError(Code, Detail);
