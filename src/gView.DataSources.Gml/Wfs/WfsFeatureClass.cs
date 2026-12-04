using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using gView.Interoperability.Extensions.Features;
using System.Diagnostics;
using System.Globalization;
using System.Xml;

namespace gView.DataSources.Gml.Wfs;

/// <summary>
/// A feature type of a WFS. A query becomes GetFeature requests: the envelope as BBOX and the where clause as filter go
/// to the server, the features come page by page with <c>count</c> and <c>startIndex</c> where the server pages.
/// The object ids are the numbers of the features in the answer, so they hold for one query only.
/// </summary>
public class WfsFeatureClass : FileFeatureClass
{
    private const int DefaultPageSize = 1000;
    private const int MaxPageSize = 10000;

    private readonly WfsDatasetBase _dataset;

    public WfsFeatureClass(WfsDatasetBase dataset, WfsFeatureType type, WfsSchema schema)
        : base(dataset, type.Name, schema.GeometryType, schema.SpatialReference, schema.Fields, EnvelopeOf(type, schema.SpatialReference), 0, () => [])
    {
        _dataset = dataset;
        FeatureType = type;
        GeometryProperty = schema.GeometryProperty;
    }

    public WfsFeatureType FeatureType { get; }

    /// <summary>The geometry property of the feature type, for BBOX filters; null if unknown.</summary>
    public string? GeometryProperty { get; }

    /// <summary>What the last query noticed, e.g. that the server cut the answer; empty if nothing.</summary>
    public string LastWarning { get; private set; } = "";

    private WfsCapabilities Capabilities => _dataset.Capabilities ?? throw new InvalidOperationException("The WFS is not open");

    public override async Task<int> CountFeatures()
    {
        if (Capabilities.Version == WfsClientVersion.V100)
        {
            return 0;   // WFS 1.0.0 can't count
        }
        var url = Url(("RESULTTYPE", "hits"));
        await using var stream = await _dataset.Connection.GetAsync(url);
        using var reader = XmlReader.Create(stream, GmlFeatureStream.ReaderSettings);
        GmlRoot? root = null;
        foreach (var _ in GmlFeatureStream.Read(reader, r => root = r))
        {
            break;
        }
        return int.TryParse(root?.NumberMatched ?? root?.NumberReturned, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ? count : 0;
    }

    protected override IEnumerable<IFeature> Read(IQueryFilter? filter)
    {
        if (filter is IRowIDFilter)
        {
            throw new NotSupportedException("A WFS has no object ids to query: filter by a field instead");
        }

        var capabilities = Capabilities;
        var where = WfsFilterWriter.Where(filter?.WhereClause);
        var envelope = (filter as ISpatialFilter)?.Geometry?.Envelope;
        var (srsName, swap) = SrsName(capabilities.Version);
        var filterXml = WfsFilterWriter.Write(where, envelope, GeometryProperty, srsName, swap, capabilities.Version);
        var info = new FileClassInfo(Name, "*", GeometryType, SpatialReference, (Framework.Data.FieldCollection)Fields, Envelope, 0);

        var pageSize = Math.Min(_dataset.Connection.PageSize ?? capabilities.CountDefault ?? DefaultPageSize, MaxPageSize);
        var paging = capabilities.Paging;
        var count = capabilities.Version == WfsClientVersion.V200 ? "COUNT" : "MAXFEATURES";
        LastWarning = "";

        for (var start = 0; ; )
        {
            var url = Url(("SRSNAME", capabilities.Version == WfsClientVersion.V100 ? null : srsName), ("FILTER", filterXml),
                (count, paging || _dataset.Connection.PageSize.HasValue ? pageSize.ToString(CultureInfo.InvariantCulture) : null),
                ("STARTINDEX", paging ? start.ToString(CultureInfo.InvariantCulture) : null));

            using var stream = Task.Run(() => _dataset.Connection.GetAsync(url)).GetAwaiter().GetResult();
            using var reader = XmlReader.Create(stream, GmlFeatureStream.ReaderSettings);
            GmlRoot? root = null;
            var read = 0;
            foreach (var feature in GmlFileFormat.ReadFeatures(GmlFeatureStream.Read(reader, r => root = r), info))
            {
                read++;
                yield return feature;
            }

            var matched = int.TryParse(root?.NumberMatched, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ? m : (int?)null;
            if (!paging)
            {
                if (matched > read)
                {
                    LastWarning = $"The WFS answered {read:N0} of {matched:N0} features of {Name}: it doesn't page, the rest is missing";
                    _dataset.LastErrorMessage = LastWarning;
                    Trace.TraceWarning(LastWarning);
                }
                yield break;
            }
            start += read;
            if (read == 0 || read < pageSize || matched <= start)
            {
                yield break;
            }
        }
    }

    /// <summary>A GetFeature request for the feature type with more parameters.</summary>
    private string Url(params (string Name, string? Value)[] parameters)
    {
        var capabilities = Capabilities;
        return WfsConnection.Append(capabilities.GetFeatureUrl ?? _dataset.Connection.Url,
            new (string, string?)[]
            {
                ("SERVICE", "WFS"), ("VERSION", capabilities.VersionText), ("REQUEST", "GetFeature"),
                (capabilities.Version == WfsClientVersion.V200 ? "TYPENAMES" : "TYPENAME", FeatureType.Name)
            }.Concat(parameters).ToArray());
    }

    /// <summary>The srsName asked for and whether its coordinates are northing first (ADR 0005); WFS 1.0.0 is x/y.</summary>
    private (string? SrsName, bool Swap) SrsName(WfsClientVersion version)
    {
        if (FileSpatialReferences.Epsg(SpatialReference) is not { } epsg)
        {
            return (null, false);
        }
        if (version == WfsClientVersion.V100)
        {
            return ($"EPSG:{epsg}", false);
        }
        var crs = CrsReference.FromEpsg(epsg, CrsNotation.Urn);
        return (crs.Name, crs.HasNorthingFirst(SpatialReference));
    }

    static private IEnvelope? EnvelopeOf(WfsFeatureType type, ISpatialReference? spatialReference)
    {
        if (type.Wgs84Box is not { } box)
        {
            return null;
        }
        IEnvelope envelope = new Envelope(box[0], box[1], box[2], box[3]);
        if (spatialReference is null || FileSpatialReferences.Epsg(spatialReference) == 4326)
        {
            return envelope;
        }
        try
        {
            return GeometricTransformerFactory.Transform2D(envelope, FileSpatialReferences.FromEpsg(4326)!, spatialReference, null)?.Envelope ?? envelope;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }
}
