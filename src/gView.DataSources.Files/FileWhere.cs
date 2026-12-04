using gView.Framework.Core.Data;
using gView.Interoperability.Extensions.Cql2;

namespace gView.DataSources.Files;

/// <summary>
/// A where clause on the features of a file: read as CQL2 text, whose comparisons, AND, OR, NOT, LIKE, IN, BETWEEN and
/// IS NULL are those of SQL. Field names are found without regard to case; <c>[name]</c> may quote them as in gView.
/// </summary>
public sealed class FileWhere
{
    private readonly CqlPredicate _predicate;

    private FileWhere(CqlPredicate predicate) => _predicate = predicate;

    /// <summary>The where clause, null if it is empty.</summary>
    /// <exception cref="ArgumentException">The where clause is no simple condition on fields</exception>
    public static FileWhere? Parse(string? whereClause)
        => Predicate(whereClause) is { } predicate ? new FileWhere(predicate) : null;

    /// <summary>The CQL2 tree of a where clause, null if it is empty; also for the WFS client, which writes it as a filter.</summary>
    /// <exception cref="ArgumentException">The where clause is no simple condition on fields</exception>
    public static CqlPredicate? Predicate(string? whereClause)
    {
        var text = whereClause?.Trim() ?? "";
        if (text.Length == 0)
        {
            return null;
        }
        try
        {
            return CqlTextParser.Parse(Unbracket(text));
        }
        catch (Exception ex) when (ex is CqlException or FormatException)
        {
            throw new ArgumentException($"The where clause can't be applied to a file: {ex.Message}", nameof(whereClause), ex);
        }
    }

    public bool Matches(IFeature feature)
        => CqlEvaluator.Evaluate(_predicate, name => Value(feature, name));

    static private object? Value(IFeature feature, string name)
    {
        var field = feature.Fields.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new CqlException($"The where clause names the field '{name}', which the file doesn't have");
        return field.Value;
    }

    // [field] of gView and SQL Server as "field" of CQL2, outside of string literals
    static private string Unbracket(string text)
    {
        var result = new System.Text.StringBuilder(text.Length);
        var inString = false;
        foreach (var c in text)
        {
            if (c == '\'')
            {
                inString = !inString;
            }
            result.Append(!inString && c is '[' or ']' ? '"' : c);
        }
        return result.ToString();
    }
}
