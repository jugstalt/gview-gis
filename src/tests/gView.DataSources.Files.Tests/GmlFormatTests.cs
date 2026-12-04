using gView.DataSources.Gml;
using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;
using Path = System.IO.Path;

namespace gView.DataSources.Files.Tests;

public class GmlFormatTests
{
    private const string Gml2 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <wfs:FeatureCollection xmlns:wfs="http://www.opengis.net/wfs" xmlns:gml="http://www.opengis.net/gml" xmlns:app="http://example.com/app">
          <gml:featureMember>
            <app:parcels fid="parcels.1">
              <app:id>17</app:id><app:code>007</app:code><app:area>12.5</app:area>
              <app:geom><gml:Polygon srsName="EPSG:31256"><gml:outerBoundaryIs><gml:LinearRing><gml:coordinates>0,0 10,0 10,10 0,10 0,0</gml:coordinates></gml:LinearRing></gml:outerBoundaryIs></gml:Polygon></app:geom>
            </app:parcels>
          </gml:featureMember>
          <gml:featureMember>
            <app:wells fid="wells.1"><app:name>A</app:name><app:geom><gml:Point srsName="EPSG:31256"><gml:coordinates>5,5</gml:coordinates></gml:Point></app:geom></app:wells>
          </gml:featureMember>
          <gml:featureMember>
            <app:parcels fid="parcels.2">
              <app:id>18</app:id><app:code>012</app:code><app:area>3</app:area>
              <app:geom><gml:Polygon srsName="EPSG:31256"><gml:outerBoundaryIs><gml:LinearRing><gml:coordinates>20,20 30,20 30,30 20,20</gml:coordinates></gml:LinearRing></gml:outerBoundaryIs></gml:Polygon></app:geom>
            </app:parcels>
          </gml:featureMember>
        </wfs:FeatureCollection>
        """;

    [Fact]
    public void Gml2WithoutSchemaHasAClassPerTypeWithGuessedFields()
    {
        using var folder = new TempFolder();
        var path = folder.File("mixed.gml", Gml2);

        var scan = GmlFileFormat.Instance.Scan(path, new FileConnection(path));

        Assert.Equal(["parcels", "wells"], scan.Classes.Select(c => c.Name));
        var parcels = scan.Class("parcels");
        Assert.Equal(GeometryType.Polygon, parcels.GeometryType);
        Assert.Equal(2, parcels.Count);
        Assert.Equal(FieldType.integer, parcels.Field("id").type);
        Assert.Equal(FieldType.String, parcels.Field("code").type);
        Assert.Equal(FieldType.Double, parcels.Field("area").type);
        Assert.Equal(31256, FileSpatialReferences.Epsg(parcels.SpatialReference));
        Assert.Equal(30, parcels.Envelope!.MaxX);
        Assert.Equal(GeometryType.Point, scan.Class("wells").GeometryType);

        var features = GmlFileFormat.Instance.Read(path, parcels, new FileConnection(path)).ToList();
        Assert.Equal(2, features.Count);
        Assert.Equal("parcels.2", features[1][GmlFileFormat.IdField]);
        Assert.Equal("012", features[1]["code"]);
        Assert.Equal(18, features[1]["id"]);
        Assert.IsAssignableFrom<IPolygon>(features[0].Shape);
    }

    [Fact]
    public void Gml32WithUrnSrsNameIsReadNorthingFirst()
    {
        using var folder = new TempFolder();
        var path = folder.File("points.gml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <wfs:FeatureCollection xmlns:wfs="http://www.opengis.net/wfs/2.0" xmlns:gml="http://www.opengis.net/gml/3.2" xmlns:app="http://example.com/app">
              <wfs:member>
                <app:stops gml:id="s1"><app:name>Center</app:name>
                  <app:geom><gml:Point srsName="urn:ogc:def:crs:EPSG::4326" gml:id="p1"><gml:pos>48.2 16.3</gml:pos></gml:Point></app:geom>
                </app:stops>
              </wfs:member>
            </wfs:FeatureCollection>
            """);

        var scan = GmlFileFormat.Instance.Scan(path, new FileConnection(path));
        var feature = GmlFileFormat.Instance.Read(path, scan.Class("stops"), new FileConnection(path)).Single();

        var point = Assert.IsAssignableFrom<IPoint>(feature.Shape);
        Assert.Equal(16.3, point.X, 9);
        Assert.Equal(48.2, point.Y, 9);
        Assert.Equal("s1", feature[GmlFileFormat.IdField]);
    }

    [Fact]
    public void Gml31CurveSegmentsAreJoined()
    {
        using var folder = new TempFolder();
        var path = folder.File("roads.gml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <gml:FeatureCollection xmlns:gml="http://www.opengis.net/gml" xmlns:app="http://example.com/app">
              <gml:featureMember>
                <app:roads gml:id="r1">
                  <app:geom><gml:Curve srsName="EPSG:31256"><gml:segments>
                    <gml:LineStringSegment><gml:posList>0 0 1 1</gml:posList></gml:LineStringSegment>
                    <gml:LineStringSegment><gml:posList>1 1 2 0</gml:posList></gml:LineStringSegment>
                  </gml:segments></gml:Curve></app:geom>
                </app:roads>
              </gml:featureMember>
            </gml:FeatureCollection>
            """);

        var scan = GmlFileFormat.Instance.Scan(path, new FileConnection(path));
        var roads = scan.Class("roads");
        Assert.Equal(GeometryType.Polyline, roads.GeometryType);
        var line = Assert.IsAssignableFrom<IPolyline>(GmlFileFormat.Instance.Read(path, roads, new FileConnection(path)).Single().Shape);
        Assert.Equal(3, line[0].PointCount);
    }

    [Fact]
    public void WrittenGml32IsReadBackWithItsSchema()
    {
        using var folder = new TempFolder();
        var srs = FileSpatialReferences.FromEpsg(31256)!;
        var fields = TestFeatures.Fields(new Field("name", FieldType.String, 50), new Field("lanes", FieldType.integer),
            new Field("opened", FieldType.Date), new Field("length", FieldType.Double));
        using (var writer = GmlFileFormat.Instance.CreateWriter(folder.Path, "roads", new GeometryDef(GeometryType.Polyline, srs), fields))
        {
            writer.Write(TestFeatures.Feature(new Polyline(new gView.Framework.Geometry.Path([new Point(0, 0), new Point(10, 5)])),
                ("name", "Main <Street> & Co"), ("lanes", 2), ("opened", new DateTime(2020, 5, 1)), ("length", 11.18)));
            writer.Write(TestFeatures.Feature(null, ("name", "Nowhere"), ("lanes", null)));
            writer.Close();
        }

        Assert.True(File.Exists(Path.Combine(folder.Path, "roads.xsd")));
        var path = Path.Combine(folder.Path, "roads.gml");
        Assert.Contains("numberMatched=\"0000000002\"", File.ReadAllText(path));

        var scan = GmlFileFormat.Instance.Scan(path, new FileConnection(path));
        var roads = scan.Class("roads");
        Assert.Equal(GeometryType.Polyline, roads.GeometryType);
        Assert.Equal(31256, FileSpatialReferences.Epsg(roads.SpatialReference));
        Assert.Equal(FieldType.integer, roads.Field("lanes").type);
        Assert.Equal(FieldType.Date, roads.Field("opened").type);

        var features = GmlFileFormat.Instance.Read(path, roads, new FileConnection(path)).ToList();
        Assert.Equal("Main <Street> & Co", features[0]["name"]);
        Assert.Equal(2, features[0]["lanes"]);
        Assert.Equal(new DateTime(2020, 5, 1), features[0]["opened"]);
        Assert.Equal(10, Assert.IsAssignableFrom<IPolyline>(features[0].Shape)[0][1].X);
        Assert.Null(features[1].Shape);
        Assert.Null(features[1]["lanes"]);
    }

    [Fact]
    public async Task DatasetFiltersByWhereAndEnvelope()
    {
        using var folder = new TempFolder();
        var path = folder.File("mixed.gml", Gml2);
        using var dataset = new GmlDataset();
        await dataset.SetConnectionString(path);
        Assert.True(await dataset.Open(), dataset.LastErrorMessage);

        var parcels = (IFeatureClass)(await dataset.Element("parcels")).Class;

        Assert.Equal([18], await Ids(parcels, new QueryFilter { WhereClause = "code = '012'" }));
        Assert.Equal([17], await Ids(parcels, new QueryFilter { WhereClause = "area > 10 and id in (17, 18)" }));
        Assert.Equal([17], await Ids(parcels, new SpatialFilter { Geometry = new Envelope(-1, -1, 5, 5), SubFields = "*" }));
    }

    static private async Task<List<int>> Ids(IFeatureClass featureClass, IQueryFilter filter)
    {
        filter.SubFields = "*";
        var ids = new List<int>();
        using var cursor = await featureClass.GetFeatures(filter);
        while (await cursor.NextFeature() is { } feature)
        {
            ids.Add((int)feature["id"]);
        }
        return ids;
    }
}
