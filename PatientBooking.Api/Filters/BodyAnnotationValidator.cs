using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;

namespace PatientBooking.Api.Filters;

// MVC [ApiController] body validation: every ValidationAttribute on its own (Required does not stop EmailAddress),
// plus an implicit Required for non-nullable reference properties. Same keys and messages as the MVC responses.
internal sealed class BodyAnnotationValidator
{
    private readonly PropertyRule[] rules;

    private BodyAnnotationValidator(PropertyRule[] rules) => this.rules = rules;

    public static BodyAnnotationValidator For(Type bodyType)
    {
        // Collections and strings have no properties to validate (MVC found nothing that can fail inside them either).
        if (bodyType == typeof(string) || typeof(IEnumerable).IsAssignableFrom(bodyType))
        {
            return new BodyAnnotationValidator([]);
        }

        NullabilityInfoContext nullability = new();
        PropertyRule[] propertyRules = bodyType
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanRead && property.GetIndexParameters().Length == 0)
            .Select(property =>
            {
                ValidationAttribute[] attributes =
                [
                    .. property.GetCustomAttributes<ValidationAttribute>(inherit: true)
                ];
                bool implicitRequired = !property.PropertyType.IsValueType && nullability.Create(
                    property
                ).ReadState == NullabilityState.NotNull && !attributes.OfType<RequiredAttribute>().Any();
                return new PropertyRule(property, implicitRequired, attributes);
            })
            .Where(rule => rule.ImplicitRequired || rule.Attributes.Length > 0)
            .ToArray();

        return new BodyAnnotationValidator(propertyRules);
    }

    public void Validate(object model, ValidationErrors errors)
    {
        foreach (PropertyRule rule in rules)
        {
            string name = rule.Property.Name;
            object? value = rule.Property.GetValue(model);

            if (rule.ImplicitRequired && value is null)
            {
                errors.Add(name, string.Format(CultureInfo.InvariantCulture, "The {0} field is required.", name));
            }

            ValidationContext context = new(model) { MemberName = name, DisplayName = name };
            IEnumerable<string> messages = rule
                .Attributes
                .Select(attribute => attribute.GetValidationResult(value, context)?.ErrorMessage)
                .OfType<string>();

            foreach (string message in messages)
            {
                errors.Add(name, message);
            }
        }
    }

    private sealed record PropertyRule(PropertyInfo Property, bool ImplicitRequired, ValidationAttribute[] Attributes);
}
