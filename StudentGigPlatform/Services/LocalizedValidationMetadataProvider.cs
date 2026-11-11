using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.Extensions.Localization;

namespace StudentGigPlatform.Services;

/// <summary>
/// Makes validation messages translatable everywhere, including in models we don't own
/// (the built-in Identity pages such as Login/Register).
///
/// WHY? MVC only translates a validation attribute when it has an explicit ErrorMessage, and only
/// translates a field name when it has [Display(Name = ...)]. Identity's models use plain [Required],
/// [EmailAddress] and properties like "Email" with no [Display]. This provider fills in an English
/// ErrorMessage template (which is then looked up in SharedResource.th.resx) and, for properties
/// without [Display], uses the translated property name.
/// </summary>
public class LocalizedValidationMetadataProvider : IValidationMetadataProvider, IDisplayMetadataProvider
{
    private readonly IStringLocalizerFactory _factory;

    public LocalizedValidationMetadataProvider(IStringLocalizerFactory factory) => _factory = factory;

    public void CreateValidationMetadata(ValidationMetadataProviderContext context)
    {
        foreach (var attribute in context.ValidationMetadata.ValidatorMetadata.OfType<ValidationAttribute>())
        {
            if (attribute.ErrorMessage is not null || attribute.ErrorMessageResourceName is not null) continue;

            attribute.ErrorMessage = attribute switch
            {
                RequiredAttribute => "The {0} field is required.",
                EmailAddressAttribute => "The {0} field is not a valid e-mail address.",
                PhoneAttribute => "The {0} field is not a valid phone number.",
                CompareAttribute => "'{0}' and '{1}' do not match.",
                StringLengthAttribute s when s.MinimumLength > 0 => "{0} must be between {2} and {1} characters.",
                StringLengthAttribute => "{0} must be at most {1} characters.",
                RangeAttribute => "The field {0} must be between {1} and {2}.",
                _ => null
            };
        }
    }

    public void CreateDisplayMetadata(DisplayMetadataProviderContext context)
    {
        // Runs after MVC's DataAnnotations provider, so DisplayName is only null when there is no [Display].
        if (context.Key.MetadataKind != ModelMetadataKind.Property
            || context.DisplayMetadata.DisplayName is not null
            || context.Key.Name is not { } propertyName)
            return;

        var localizer = _factory.Create(typeof(SharedResource));
        context.DisplayMetadata.DisplayName = () => localizer[propertyName];
    }
}
