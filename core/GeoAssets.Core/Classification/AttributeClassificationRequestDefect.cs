namespace GeoAssets.Core.Classification;

/// <summary>Why an <see cref="AttributeClassificationRequest"/> is refused (XD01-502), as a stable, typed value.</summary>
public enum AttributeClassificationRequestDefect
{
    /// <summary>The asset type id is blank or longer than <see cref="AttributeClassificationRequest.MaxAssetTypeIdLength"/>.</summary>
    InvalidAssetTypeId,

    /// <summary>The field is blank.</summary>
    MissingField,

    /// <summary>The field is longer than <see cref="AttributeClassificationRequest.MaxFieldLength"/>.</summary>
    FieldTooLong,

    /// <summary>The field has a character other than a letter, a digit, <c>_ . - :</c> or an inner space.</summary>
    InvalidFieldCharacters,

    /// <summary>The method is not an <see cref="AttributeClassificationMethod"/>.</summary>
    UnknownMethod,

    /// <summary>The classes are outside <see cref="AttributeClassificationRequest.MinClasses"/>–<see cref="AttributeClassificationRequest.MaxClasses"/>.</summary>
    ClassesOutOfRange,

    /// <summary>The category cap is outside 1–<see cref="AttributeClassificationRequest.MaxCategoriesLimit"/>.</summary>
    MaxCategoriesOutOfRange,
}
