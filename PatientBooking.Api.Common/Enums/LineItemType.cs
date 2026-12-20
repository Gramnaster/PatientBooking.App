namespace PatientBooking.Api.Common.Enums;

/// <summary>Classifies the pricing type of a booking line item.</summary>
public enum LineItemType
{
    /// <summary>Unspecified or default line item type.</summary>
    None = 0,
    /// <summary>Standard returning-patient appointment charge.</summary>
    Standard = 1,
    /// <summary>First-time patient appointment charge.</summary>
    FirstTime = 2,
}
