#nullable enable

using gView.Framework.Core.Data;

namespace gView.Framework.Cartography.Rendering.Extensions;

internal static class FieldExtensions
{
    public static bool IsTextField(this IField field)
        => field.type is FieldType.String or FieldType.NString or FieldType.character;

    public static bool IsIntegerField(this IField field)
        => field.type is FieldType.integer or FieldType.smallinteger or FieldType.biginteger or FieldType.ID;

    public static bool IsNumericField(this IField field)
        => field.IsIntegerField() || field.type is FieldType.Float or FieldType.Double;
}
