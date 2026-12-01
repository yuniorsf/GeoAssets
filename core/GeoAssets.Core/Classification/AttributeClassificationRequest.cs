using System.Text.Json.Serialization;

namespace GeoAssets.Core.Classification;

/// <summary>
/// What <see cref="IAttributeClassificationQuery.ClassifyAsync"/> classifies (XD01-502): the custom attribute
/// <paramref name="Field"/> of one asset type's features, split by <paramref name="Method"/> into
/// <paramref name="Classes"/> numeric ranges (<see cref="AttributeClassificationMethod.EqualInterval"/>,
/// <see cref="AttributeClassificationMethod.Quantiles"/>; <c>null</c> = <see cref="DefaultClasses"/>) or into at most
/// <paramref name="MaxCategories"/> distinct values (<see cref="AttributeClassificationMethod.UniqueValues"/>; <c>null</c>
/// = <see cref="DefaultMaxCategories"/>). <see cref="FindDefect"/> answers whether it is valid.
/// </summary>
public sealed record AttributeClassificationRequest(
    [property: JsonRequired] string Field,
    [property: JsonRequired] AttributeClassificationMethod Method,
    int? Classes = null,
    int? MaxCategories = null)
{
    /// <summary>The longest asset type id (the store's <c>AssetTypeId</c> column).</summary>
    public const int MaxAssetTypeIdLength = 36;

    /// <summary>The longest field name.</summary>
    public const int MaxFieldLength = 128;

    /// <summary>The fewest ranges a numeric method splits into.</summary>
    public const int MinClasses = 2;

    /// <summary>The most ranges a numeric method splits into.</summary>
    public const int MaxClasses = 20;

    /// <summary>The ranges a numeric method splits into when <see cref="Classes"/> is <c>null</c>.</summary>
    public const int DefaultClasses = 5;

    /// <summary>The distinct values <see cref="AttributeClassificationMethod.UniqueValues"/> answers when <see cref="MaxCategories"/> is <c>null</c>.</summary>
    public const int DefaultMaxCategories = 50;

    /// <summary>The most distinct values <see cref="AttributeClassificationMethod.UniqueValues"/> answers.</summary>
    public const int MaxCategoriesLimit = 100;

    /// <summary>The ranges a numeric method splits into.</summary>
    [JsonIgnore]
    public int EffectiveClasses => Classes ?? DefaultClasses;

    /// <summary>The most distinct values <see cref="AttributeClassificationMethod.UniqueValues"/> answers.</summary>
    [JsonIgnore]
    public int EffectiveMaxCategories => MaxCategories ?? DefaultMaxCategories;

    /// <summary>
    /// Why classifying this request over <paramref name="assetTypeId"/>'s features is refused; <c>null</c> when it is
    /// valid. <see cref="Classes"/> and <see cref="MaxCategories"/> are checked whenever given, whatever the method.
    /// </summary>
    public AttributeClassificationRequestDefect? FindDefect(string? assetTypeId)
    {
        if (string.IsNullOrWhiteSpace(assetTypeId) || assetTypeId.Length > MaxAssetTypeIdLength)
            return AttributeClassificationRequestDefect.InvalidAssetTypeId;
        if (FindFieldDefect(Field) is { } fieldDefect) return fieldDefect;
        if (!Enum.IsDefined(Method)) return AttributeClassificationRequestDefect.UnknownMethod;
        if (Classes is { } classes && (classes < MinClasses || classes > MaxClasses))
            return AttributeClassificationRequestDefect.ClassesOutOfRange;
        if (MaxCategories is { } maxCategories && (maxCategories < 1 || maxCategories > MaxCategoriesLimit))
            return AttributeClassificationRequestDefect.MaxCategoriesOutOfRange;
        return null;
    }

    private static AttributeClassificationRequestDefect? FindFieldDefect(string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return AttributeClassificationRequestDefect.MissingField;
        if (field.Length > MaxFieldLength) return AttributeClassificationRequestDefect.FieldTooLong;
        if (char.IsWhiteSpace(field[0]) || char.IsWhiteSpace(field[^1]) || !field.All(IsFieldCharacter))
            return AttributeClassificationRequestDefect.InvalidFieldCharacters;
        return null;
    }

    private static bool IsFieldCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '.' or '-' or ':' or ' ';
}
