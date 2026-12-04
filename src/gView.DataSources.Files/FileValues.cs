using gView.Framework.Core.Data;
using gView.Framework.Data;
using System.Globalization;

namespace gView.DataSources.Files;

/// <summary>Values of file formats, which keep everything as text: parsed by the type of a field, written invariant.</summary>
public static class FileValues
{
    public const string IdField = "oid";
    public const string ShapeField = "geometry";

    /// <summary>The value of a text by the type of its field; text that doesn't fit stays text, an empty text is null.</summary>
    public static object? Parse(string? text, FieldType type)
    {
        if (text is null)
        {
            return null;
        }
        var trimmed = text.Trim();
        switch (type)
        {
            case FieldType.String:
            case FieldType.NString:
            case FieldType.character:
                return text;
            case FieldType.ID:
            case FieldType.integer:
            case FieldType.smallinteger:
                return trimmed.Length == 0 ? null
                    : int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : text;
            case FieldType.biginteger:
                return trimmed.Length == 0 ? null
                    : long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : text;
            case FieldType.Double:
            case FieldType.Float:
                return trimmed.Length == 0 ? null
                    : double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : text;
            case FieldType.boolean:
                return trimmed.ToLowerInvariant() switch
                {
                    "" => null,
                    "true" or "1" => true,
                    "false" or "0" => false,
                    _ => text
                };
            case FieldType.Date:
                return trimmed.Length == 0 ? null
                    : DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : text;
            default:
                return text;
        }
    }

    /// <summary>A value as invariant text: numbers with a point, dates ISO 8601, booleans lower case; null stays null.</summary>
    public static string? Format(object? value) => value switch
    {
        null or DBNull => null,
        string s => s,
        bool b => b ? "true" : "false",
        DateTime d => d.TimeOfDay == TimeSpan.Zero && d.Kind != DateTimeKind.Utc
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : d.ToString("o", CultureInfo.InvariantCulture),
        DateTimeOffset o => o.ToString("o", CultureInfo.InvariantCulture),
        double v => v.ToString("R", CultureInfo.InvariantCulture),
        float v => v.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    /// <summary>The fields a file feature class starts with: <c>oid</c> and the geometry.</summary>
    public static FieldCollection BaseFields()
    {
        var fields = new FieldCollection();
        fields.Add(new Field(IdField, FieldType.ID));
        fields.Add(new Field(ShapeField, FieldType.Shape));
        return fields;
    }

    /// <summary>The fields of a definition that hold values: without id and geometry.</summary>
    public static IReadOnlyList<IField> ValueFields(IFieldCollection fields)
        => fields.ToEnumerable().Where(f => f.type is not (FieldType.ID or FieldType.Shape or FieldType.GEOMETRY or FieldType.GEOGRAPHY)).ToList();
}

/// <summary>
/// Guesses field types from text values, e.g. of a GML without schema: whole numbers as integer or big integer, other
/// numbers as double, true/false as boolean, ISO dates as date, the rest as text of the longest length seen.
/// </summary>
public sealed class FieldGuess
{
    /// <summary>How many values of a field are looked at, as Write Features of Pipe does.</summary>
    public const int MaxSamples = 1000;

    private readonly List<string> _order = new();
    private readonly Dictionary<string, Candidate> _fields = new(StringComparer.Ordinal);

    /// <summary>Looks at one value; null values say only that the field exists.</summary>
    public void Add(string name, string? value)
    {
        if (!_fields.TryGetValue(name, out var candidate))
        {
            _fields[name] = candidate = new Candidate();
            _order.Add(name);
        }
        candidate.Add(value);
    }

    /// <summary>The fields in the order they were first seen.</summary>
    public IEnumerable<IField> Fields() => _order.Select(name => _fields[name].ToField(name));

    private sealed class Candidate
    {
        private int _samples;
        private bool _integer = true, _long = true, _double = true, _boolean = true, _date = true, _any;
        private int _length;

        public void Add(string? value)
        {
            if (value is null || _samples >= MaxSamples)
            {
                return;
            }
            var text = value.Trim();
            _length = Math.Max(_length, value.Length);
            if (text.Length == 0)
            {
                return;
            }
            _samples++;
            _any = true;
            _integer &= int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) && !HasLeadingZero(text);
            _long &= long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _) && !HasLeadingZero(text);
            _double &= double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _) && !HasLeadingZero(text);
            _boolean &= text is "true" or "false";
            _date &= text.Length >= 10 && char.IsDigit(text[0]) && text[4] == '-'
                     && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _);
        }

        // "007" is a code, not a number
        static private bool HasLeadingZero(string text) => text.Length > 1 && text[0] == '0' && char.IsDigit(text[1]);

        public IField ToField(string name)
            => !_any ? new Field(name, FieldType.String, Math.Max(_length, 1))
                : _integer ? new Field(name, FieldType.integer)
                : _long ? new Field(name, FieldType.biginteger)
                : _double ? new Field(name, FieldType.Double)
                : _boolean ? new Field(name, FieldType.boolean)
                : _date ? new Field(name, FieldType.Date)
                : new Field(name, FieldType.String, Math.Max(_length, 1));
    }
}
