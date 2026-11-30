#nullable enable

using gView.Framework.Core.Carto;
using gView.Framework.Core.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace gView.Framework.Cartography.Rendering.QueryRestrictions
{
    /// <summary>
    /// Why the "query only features of these classes" option of a renderer can (not) be used.
    /// </summary>
    public enum QueryRestrictionAvailability
    {
        Available,
        /// <summary>the renderer draws all other values: every feature is needed</summary>
        AllOtherValues,
        NoValueField,
        /// <summary>only text and integer fields (Value Map) or numeric fields (Quantity)</summary>
        FieldType,
        TooManyValues,
        NoClasses,
        /// <summary>Value Map with legend ordering: only the simple cartographic method</summary>
        CartographicMethod
    }

    public static class QueryRestrictionBuilder
    {
        public const int MaxValues = 500;

        public static bool IsTextField(this IField field)
            => field.type is FieldType.String or FieldType.NString or FieldType.character;

        public static bool IsIntegerField(this IField field)
            => field.type is FieldType.integer or FieldType.smallinteger or FieldType.biginteger or FieldType.ID;

        public static bool IsNumericField(this IField field)
            => field.IsIntegerField() || field.type is FieldType.Float or FieldType.Double;

        /// <summary>
        /// "field IN ('a','b')" for text, "field IN (1,2)" for integer fields. Null if a value
        /// can't be written for the field type (eg. "x" for an integer field): <see cref="QueryRestriction.AllFeatures"/>.
        /// </summary>
        public static QueryRestriction InList(IField field, IEnumerable<string> values, SqlDialect dialect = SqlDialect.Unknown)
        {
            if (Column(field.name, dialect) is not { } column)
            {
                return QueryRestriction.AllFeatures;
            }

            var literals = new List<string>();

            foreach (var value in values.Distinct())
            {
                if (field.IsTextField())
                {
                    literals.Add($"'{value.Replace("'", "''")}'");
                }
                else if (field.IsIntegerField()
                         && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    literals.Add(number.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    return QueryRestriction.AllFeatures;
                }
            }

            return literals.Count switch
            {
                0 => QueryRestriction.NoFeatures,
                1 => QueryRestriction.Where($"{column} = {literals[0]}"),
                _ => QueryRestriction.Where($"{column} IN ({String.Join(",", literals)})")
            };
        }

        /// <summary>
        /// "(field >= min AND field <= max) OR ..." (both ends included, like the Quantity renderer draws).
        /// </summary>
        public static QueryRestriction Ranges(IField field, IEnumerable<(double min, double max)> ranges, SqlDialect dialect = SqlDialect.Unknown)
        {
            if (Column(field.name, dialect) is not { } column)
            {
                return QueryRestriction.AllFeatures;
            }

            var parts = ranges
                .Select(r => $"({column} >= {Number(r.min)} AND {column} <= {Number(r.max)})")
                .Distinct()
                .ToArray();

            return parts.Length == 0
                ? QueryRestriction.NoFeatures
                : QueryRestriction.Where(String.Join(" OR ", parts));
        }

        /// <summary>
        /// The field as written in the where clause: a plain name (letters, digits, _) as it is, except a mixed/upper case
        /// name on PostgreSQL (unquoted names are folded to lower case there); other names quoted in the dialect.
        /// Null if the name can't be written safely (unknown dialect): no restriction, the layer draws as without it.
        /// </summary>
        internal static string? Column(string name, SqlDialect dialect)
        {
            bool plain = name.Length > 0
                         && (Char.IsAsciiLetter(name[0]) || name[0] == '_')
                         && name.All(c => Char.IsAsciiLetterOrDigit(c) || c == '_');

            if (plain && !(dialect == SqlDialect.PostgreSql && name != name.ToLowerInvariant()))
            {
                return name;
            }

            return dialect switch
            {
                SqlDialect.SqlServer => "[" + name.Replace("]", "]]") + "]",
                SqlDialect.PostgreSql or SqlDialect.SQLite => "\"" + name.Replace("\"", "\"\"") + "\"",
                _ => null
            };
        }

        private static string Number(double value)
            => value.ToString("R", CultureInfo.InvariantCulture);

        public static string Description(this QueryRestrictionAvailability availability)
            => availability switch
            {
                QueryRestrictionAvailability.Available => "",
                QueryRestrictionAvailability.AllOtherValues => "Not possible with \"All other values\": every feature is drawn.",
                QueryRestrictionAvailability.NoValueField => "Choose a value field first.",
                QueryRestrictionAvailability.FieldType => "Only for text and integer fields (Value Map) or numeric fields (Quantity).",
                QueryRestrictionAvailability.TooManyValues => $"Not used with more than {MaxValues} classes.",
                QueryRestrictionAvailability.NoClasses => "No classes.",
                QueryRestrictionAvailability.CartographicMethod => "Only with the simple cartographic method.",
                _ => availability.ToString()
            };
    }
}
