namespace PatientBooking.Api.Common.Results;

// Closed set of expected failures. Code is a stable "<module>.<reason>" key; Detail is shown to the caller.
public closed record AppError(string Code, string Detail);
