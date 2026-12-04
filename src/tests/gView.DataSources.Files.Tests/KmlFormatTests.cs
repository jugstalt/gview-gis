using gView.DataSources.Kml;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using Path = System.IO.Path;
using System.IO.Compression;

namespace gView.DataSources.Files.Tests;

public class KmlFormatTests
{
    private const string Kml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <kml xmlns="http://www.opengis.net/kml/2.2">
          <Document>
            <name>Test</name>
            <Style id="s"><LineStyle><color>ff0000ff</color></LineStyle></Style>
            <Schema name="towns" id="towns">
              <SimpleField type="int" name="population"/>
              <SimpleField type="string" name="code"/>
            </Schema>
            <Folder>
              <name>Austria</name>
              <Folder>
                <name>Vienna</name>
                <Placemark>
                  <name>Stephansplatz</name>
                  <description><![CDATA[<b>center</b>]]></description>
                  <ExtendedData><SchemaData schemaUrl="#towns"><SimpleData name="population">1900000</SimpleData><SimpleData name="code">001</SimpleData></SchemaData></ExtendedData>
                  <Point><coordinates>16.3725,48.2083,0</coordinates></Point>
                </Placemark>
              </Folder>
              <Placemark>
                <name>Route and stop</name>
                <ExtendedData><Data name="rating"><value>4.5</value></Data></ExtendedData>
                <MultiGeometry>
                  <Point><coordinates>15,47</coordinates></Point>
                  <LineString><coordinates>15,47 16,48 17,48</coordinates></LineString>
                </MultiGeometry>
              </Placemark>
            </Folder>
            <Placemark>
              <name>Park</name>
              <Polygon>
                <outerBoundaryIs><LinearRing><coordinates>0,0 10,0 10,10 0,10 0,0</coordinates></LinearRing></outerBoundaryIs>
                <innerBoundaryIs><LinearRing><coordinates>2,2 4,2 4,4 2,2</coordinates></LinearRing></innerBoundaryIs>
              </Polygon>
            </Placemark>
          </Document>
        </kml>
        """;

    [Fact]
    public void PlacemarksAreSplitIntoPointsLinesAndPolygons()
    {
        using var folder = new TempFolder();
        var path = folder.File("test.kml", Kml);

        var scan = KmlFileFormat.Instance.Scan(path, new FileConnection(path));

        Assert.Equal(["points", "lines", "polygons"], scan.Classes.Select(c => c.Name));
        var points = scan.Class("points");
        Assert.Equal(2, points.Count);
        Assert.Equal(GeometryType.Point, points.GeometryType);
        Assert.Equal(4326, FileSpatialReferences.Epsg(points.SpatialReference));
        Assert.Equal(FieldType.integer, points.Field("population").type);
        Assert.Equal(FieldType.String, points.Field("code").type);
        Assert.Equal(FieldType.Double, points.Field("rating").type);

        var features = KmlFileFormat.Instance.Read(path, points, new FileConnection(path)).ToList();
        Assert.Equal("Stephansplatz", features[0]["name"]);
        Assert.Equal("<b>center</b>", features[0]["description"]);
        Assert.Equal("Austria/Vienna", features[0]["folder"]);
        Assert.Equal(1900000, features[0]["population"]);
        Assert.Equal("001", features[0]["code"]);
        Assert.Equal("Austria", features[1]["folder"]);
        Assert.Equal(4.5, features[1]["rating"]);

        var line = KmlFileFormat.Instance.Read(path, scan.Class("lines"), new FileConnection(path)).Single();
        Assert.Equal("Route and stop", line["name"]);
        Assert.Equal(3, Assert.IsAssignableFrom<IPolyline>(line.Shape)[0].PointCount);

        var park = KmlFileFormat.Instance.Read(path, scan.Class("polygons"), new FileConnection(path)).Single();
        Assert.Null(park["folder"]);
        Assert.Equal(2, Assert.IsAssignableFrom<IPolygon>(park.Shape).RingCount);
    }

    [Fact]
    public void KmzIsReadFromItsDocKml()
    {
        using var folder = new TempFolder();
        var path = Path.Combine(folder.Path, "test.kmz");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("doc.kml").Open());
            writer.Write(Kml);
        }

        var scan = KmlFileFormat.Instance.Scan(path, new FileConnection(path));

        Assert.Equal(2, scan.Class("points").Count);
        Assert.Single(KmlFileFormat.Instance.Read(path, scan.Class("polygons"), new FileConnection(path)));
    }

    [Fact]
    public void WrittenKmlIsReadBackWithFoldersAndTypes()
    {
        using var folder = new TempFolder();
        var fields = TestFeatures.Fields(new Field("name", FieldType.String, 50), new Field("folder", FieldType.String, 50),
            new Field("population", FieldType.integer), new Field("area", FieldType.Double));
        var square = new Polygon(new Ring([new Point(0, 0), new Point(10, 0), new Point(10, 10), new Point(0, 10)]));
        square.AddRing(new Hole([new Point(2, 2), new Point(4, 2), new Point(4, 4)]));
        using (var writer = KmlFileFormat.Instance.CreateWriter(folder.Path, "districts", new GeometryDef(GeometryType.Polygon), fields))
        {
            writer.Write(TestFeatures.Feature(square, ("name", "A & B"), ("folder", "Austria/Vienna"), ("population", 1200), ("area", 96.5)));
            writer.Write(TestFeatures.Feature(square, ("name", "C"), ("folder", "Austria/Graz"), ("population", 300), ("area", null)));
            writer.Write(TestFeatures.Feature(square, ("name", "D"), ("folder", null), ("population", 7), ("area", 1.0)));
            writer.Close();
        }

        var path = Path.Combine(folder.Path, "districts.kml");
        var scan = KmlFileFormat.Instance.Scan(path, new FileConnection(path));
        var polygons = scan.Class("polygons");
        Assert.Equal(3, polygons.Count);
        Assert.Equal(FieldType.integer, polygons.Field("population").type);
        Assert.Equal(FieldType.Double, polygons.Field("area").type);

        var features = KmlFileFormat.Instance.Read(path, polygons, new FileConnection(path)).ToList();
        Assert.Equal(["Austria/Vienna", "Austria/Graz", null], features.Select(f => f["folder"]));
        Assert.Equal("A & B", features[0]["name"]);
        Assert.Equal(1200, features[0]["population"]);
        Assert.Null(features[1]["area"]);
        var polygon = Assert.IsAssignableFrom<IPolygon>(features[0].Shape);
        Assert.Equal(2, polygon.RingCount);
    }

    [Fact]
    public void KmlIsAlways4326()
        => Assert.Equal(4326, FileSpatialReferences.Epsg(((IFileFormat)KmlFileFormat.Instance).TargetSpatialReference(new GeometryDef(GeometryType.Point, FileSpatialReferences.FromEpsg(31256)!))));
}
