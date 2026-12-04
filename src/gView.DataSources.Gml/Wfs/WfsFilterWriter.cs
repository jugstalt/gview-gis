using gView.DataSources.Files;
using gView.Framework.Core.Geometry;
using gView.Framework.OGC.GML;
using gView.Interoperability.Extensions.Cql2;
using System.Globalization;
using System.Text;
using System.Xml;

namespace gView.DataSources.Gml.Wfs;

/// <summary>
/// Writes a where clause (as CQL2 tree) and the envelope of a query as filter of a GetFeature request: FES 2.0 for WFS
/// 2.0, Filter Encoding 1.1 and 1.0 for the older versions. Comparisons, AND, OR, NOT, LIKE, BETWEEN, IN and IS NULL;
/// anything else fails, because filtering on the client would load the whole feature type.
/// </summary>
public static class WfsFilterWriter
{
    private const string Fes20 = "http://www.opengis.net/fes/2.0";
    private const string Ogc = "http://www.opengis.net/ogc";

    /// <param name="geometryProperty">The geometry property of the feature type, for BBOX; null leaves it out (FES 2.0 only)</param>
    /// <param name="srsName">The srsName of the envelope, which is in that srs</param>
    /// <param name="swapAxes">Write the envelope northing first, as the srsName demands</param>
    /// <returns>The filter, null if there is nothing to filter</returns>
    /// <exception cref="NotSupportedException">The where clause has something a filter can't say</exception>
    public static string? Write(CqlPredicate? where, IEnvelope? envelope, string? geometryProperty, string? srsName, bool swapAxes, WfsClientVersion version)
    {
        if (where is null && envelope is null)
        {
            return null;
        }

        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { OmitXmlDeclaration = true }))
        {
            var context = new Context(writer, version);
            writer.WriteStartElement(context.Prefix, "Filter", context.Namespace);
            writer.WriteAttributeString("xmlns", "gml", null, context.GmlNamespace);
            if (where is not null && envelope is not null)
            {
                writer.WriteStartElement(context.Prefix, "And", context.Namespace);
                WriteBox(context, envelope, geometryProperty, srsName, swapAxes);
                WritePredicate(context, where);
                writer.WriteEndElement();
            }
            else if (envelope is not null)
            {
                WriteBox(context, envelope, geometryProperty, srsName, swapAxes);
            }
            else
            {
                WritePredicate(context, where!);
            }
            writer.WriteEndElement();
        }
        return text.ToString();
    }

    private sealed class Context(XmlWriter writer, WfsClientVersion version)
    {
        public XmlWriter Writer { get; } = writer;
        public WfsClientVersion Version { get; } = version;
        public bool Fes2 => Version == WfsClientVersion.V200;
        public string Prefix => Fes2 ? "fes" : "ogc";
        public string Namespace => Fes2 ? Fes20 : Ogc;
        public string GmlNamespace => Fes2 ? GmlGeometryWriter.Gml32Namespace : GmlGeometryWriter.Gml2Namespace;
        public string PropertyElement => Fes2 ? "ValueReference" : "PropertyName";
    }

    static private void WriteBox(Context context, IEnvelope envelope, string? geometryProperty, string? srsName, bool swapAxes)
    {
        var writer = context.Writer;
        writer.WriteStartElement(context.Prefix, "BBOX", context.Namespace);
        if (!string.IsNullOrEmpty(geometryProperty))
        {
            writer.WriteElementString(context.Prefix, context.PropertyElement, context.Namespace, geometryProperty);
        }
        else if (!context.Fes2)
        {
            throw new NotSupportedException("A BBOX of Filter Encoding 1.x needs the geometry property of the feature type");
        }

        var (minX, minY, maxX, maxY) = swapAxes
            ? (envelope.MinY, envelope.MinX, envelope.MaxY, envelope.MaxX)
            : (envelope.MinX, envelope.MinY, envelope.MaxX, envelope.MaxY);
        if (context.Version == WfsClientVersion.V100)
        {
            writer.WriteStartElement("gml", "Box", context.GmlNamespace);
            if (srsName is not null)
            {
                writer.WriteAttributeString("srsName", srsName);
            }
            writer.WriteElementString("gml", "coordinates", context.GmlNamespace, $"{N(minX)},{N(minY)} {N(maxX)},{N(maxY)}");
        }
        else
        {
            writer.WriteStartElement("gml", "Envelope", context.GmlNamespace);
            if (srsName is not null)
            {
                writer.WriteAttributeString("srsName", srsName);
            }
            writer.WriteElementString("gml", "lowerCorner", context.GmlNamespace, $"{N(minX)} {N(minY)}");
            writer.WriteElementString("gml", "upperCorner", context.GmlNamespace, $"{N(maxX)} {N(maxY)}");
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    static private void WritePredicate(Context context, CqlPredicate predicate)
    {
        var writer = context.Writer;
        switch (predicate)
        {
            case CqlAnd and:
                writer.WriteStartElement(context.Prefix, "And", context.Namespace);
                WritePredicate(context, and.Left);
                WritePredicate(context, and.Right);
                writer.WriteEndElement();
                break;
            case CqlOr or:
                writer.WriteStartElement(context.Prefix, "Or", context.Namespace);
                WritePredicate(context, or.Left);
                WritePredicate(context, or.Right);
                writer.WriteEndElement();
                break;
            case CqlNot not:
                writer.WriteStartElement(context.Prefix, "Not", context.Namespace);
                WritePredicate(context, not.Predicate);
                writer.WriteEndElement();
                break;
            case CqlComparison comparison:
                {
                    var (left, op, right) = comparison.Left is CqlProperty or CqlCaseInsensitive
                        ? (comparison.Left, comparison.Operator, comparison.Right)
                        : (comparison.Right, Mirror(comparison.Operator), comparison.Left);
                    var element = op switch
                    {
                        "=" => "PropertyIsEqualTo",
                        "<>" => "PropertyIsNotEqualTo",
                        "<" => "PropertyIsLessThan",
                        ">" => "PropertyIsGreaterThan",
                        "<=" => "PropertyIsLessThanOrEqualTo",
                        ">=" => "PropertyIsGreaterThanOrEqualTo",
                        _ => throw new NotSupportedException($"The operator {op} can't be written as a WFS filter")
                    };
                    writer.WriteStartElement(context.Prefix, element, context.Namespace);
                    if (left is CqlCaseInsensitive || right is CqlCaseInsensitive)
                    {
                        writer.WriteAttributeString("matchCase", "false");
                    }
                    WriteExpression(context, left);
                    WriteExpression(context, right);
                    writer.WriteEndElement();
                    break;
                }
            case CqlLike like:
                {
                    if (like.Negated)
                    {
                        writer.WriteStartElement(context.Prefix, "Not", context.Namespace);
                    }
                    writer.WriteStartElement(context.Prefix, "PropertyIsLike", context.Namespace);
                    writer.WriteAttributeString("wildCard", "%");
                    writer.WriteAttributeString("singleChar", "_");
                    writer.WriteAttributeString(context.Version == WfsClientVersion.V100 ? "escape" : "escapeChar", "\\");
                    if (like.Value is CqlCaseInsensitive || like.Pattern is CqlCaseInsensitive)
                    {
                        writer.WriteAttributeString("matchCase", "false");
                    }
                    WriteExpression(context, like.Value);
                    WriteExpression(context, like.Pattern);
                    writer.WriteEndElement();
                    if (like.Negated)
                    {
                        writer.WriteEndElement();
                    }
                    break;
                }
            case CqlBetween between:
                {
                    if (between.Negated)
                    {
                        writer.WriteStartElement(context.Prefix, "Not", context.Namespace);
                    }
                    writer.WriteStartElement(context.Prefix, "PropertyIsBetween", context.Namespace);
                    WriteExpression(context, between.Value);
                    writer.WriteStartElement(context.Prefix, "LowerBoundary", context.Namespace);
                    WriteExpression(context, between.Lower);
                    writer.WriteEndElement();
                    writer.WriteStartElement(context.Prefix, "UpperBoundary", context.Namespace);
                    WriteExpression(context, between.Upper);
                    writer.WriteEndElement();
                    writer.WriteEndElement();
                    if (between.Negated)
                    {
                        writer.WriteEndElement();
                    }
                    break;
                }
            case CqlIn @in:
                {
                    // IN is an OR of equals; a single value needs no OR
                    CqlPredicate equals = @in.List.Select(item => (CqlPredicate)new CqlComparison("=", @in.Value, item))
                        .Aggregate((left, right) => new CqlOr(left, right));
                    WritePredicate(context, @in.Negated ? new CqlNot(equals) : equals);
                    break;
                }
            case CqlIsNull isNull:
                if (isNull.Negated)
                {
                    writer.WriteStartElement(context.Prefix, "Not", context.Namespace);
                }
                writer.WriteStartElement(context.Prefix, "PropertyIsNull", context.Namespace);
                WriteExpression(context, isNull.Value);
                writer.WriteEndElement();
                if (isNull.Negated)
                {
                    writer.WriteEndElement();
                }
                break;
            default:
                throw new NotSupportedException($"The where clause has a condition a WFS filter can't say: {predicate.GetType().Name}");
        }
    }

    static private void WriteExpression(Context context, CqlExpression expression)
    {
        var writer = context.Writer;
        switch (expression)
        {
            case CqlProperty property:
                writer.WriteElementString(context.Prefix, context.PropertyElement, context.Namespace, property.Name);
                break;
            case CqlCaseInsensitive casei:
                WriteExpression(context, casei.Expression);
                break;
            case CqlString s:
                writer.WriteElementString(context.Prefix, "Literal", context.Namespace, s.Value);
                break;
            case CqlNumber n:
                writer.WriteElementString(context.Prefix, "Literal", context.Namespace, N(n.Value));
                break;
            case CqlBoolean b:
                writer.WriteElementString(context.Prefix, "Literal", context.Namespace, b.Value ? "true" : "false");
                break;
            case CqlDate d:
                writer.WriteElementString(context.Prefix, "Literal", context.Namespace, d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case CqlTimestamp t:
                writer.WriteElementString(context.Prefix, "Literal", context.Namespace, t.Value.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                break;
            default:
                throw new NotSupportedException($"The where clause has a value a WFS filter can't say: {expression.GetType().Name}");
        }
    }

    static private string Mirror(string op) => op switch
    {
        "<" => ">",
        ">" => "<",
        "<=" => ">=",
        ">=" => "<=",
        _ => op
    };

    static private string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The where clause of a query as CQL2 tree, null if empty; for the WFS that writes it as filter.</summary>
    public static CqlPredicate? Where(string? whereClause) => FileWhere.Predicate(whereClause);
}
