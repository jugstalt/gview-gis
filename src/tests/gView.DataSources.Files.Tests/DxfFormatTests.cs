using gView.DataSources.Dxf;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using Path = System.IO.Path;
using System.Text;

namespace gView.DataSources.Files.Tests;

public class DxfFormatTests
{
    /// <summary>A DXF from code/value pairs.</summary>
    static private string Dxf(params object[] pairs)
    {
        var text = new StringBuilder();
        for (var i = 0; i < pairs.Length; i += 2)
        {
            text.Append(pairs[i].ToString()!.PadLeft(3)).Append("\r\n").Append(Convert.ToString(pairs[i + 1], System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
        }
        return text.ToString();
    }

    static private string R12() => Dxf(
        0, "SECTION", 2, "HEADER", 9, "$ACADVER", 1, "AC1009", 9, "$DWGCODEPAGE", 3, "ANSI_1252", 0, "ENDSEC",
        0, "SECTION", 2, "TABLES",
        0, "TABLE", 2, "LAYER", 70, 2,
        0, "LAYER", 2, "ROADS", 70, 0, 62, 1, 6, "DASHED",
        0, "LAYER", 2, "BUILDINGS", 70, 0, 62, -3, 6, "CONTINUOUS",
        0, "ENDTAB", 0, "ENDSEC",
        0, "SECTION", 2, "BLOCKS",
        0, "BLOCK", 8, "0", 2, "TREE", 70, 2, 10, 0, 20, 0,
        0, "POINT", 8, "0", 10, 0, 20, 0,
        0, "ENDBLK", 8, "0",
        0, "ENDSEC",
        0, "SECTION", 2, "ENTITIES",
        0, "POINT", 5, "A1", 8, "0", 10, 1.0, 20, 2.0, 30, 0.0,
        0, "LINE", 8, "ROADS", 10, 0, 20, 0, 11, 10, 21, 0,
        0, "LWPOLYLINE", 8, "BUILDINGS", 62, 5, 90, 4, 70, 1, 10, 0, 20, 0, 42, 1.0, 10, 2, 20, 0, 10, 2, 20, 2, 10, 0, 20, 2,
        0, "CIRCLE", 8, "BUILDINGS", 10, 100, 20, 100, 40, 10,
        0, "ARC", 8, "ROADS", 6, "DOTTED", 10, 5, 20, 0, 40, 5, 50, 0, 51, 180, 210, 0, 220, 0, 230, -1,
        0, "TEXT", 8, "ROADS", 10, 3, 20, 4, 40, 2.5, 1, "Stra\\U+00DFe", 50, 30,
        0, "MTEXT", 8, "0", 10, 1, 20, 1, 40, 1, 1, "{\\fArial|b1;Grüße}\\PWorld",
        0, "INSERT", 8, "0", 66, 1, 2, "TREE", 10, 50, 20, 60, 41, 2, 42, 2, 50, 45,
        0, "ATTRIB", 8, "0", 10, 50, 20, 60, 40, 1, 1, "Oak", 2, "SPECIES", 70, 0,
        0, "SEQEND", 8, "0",
        0, "SPLINE", 8, "0", 70, 8, 71, 3,
        0, "POINT", 67, 1, 8, "0", 10, 9, 20, 9,
        0, "POLYLINE", 8, "0", 66, 1, 70, 1, 10, 0, 20, 0,
        0, "VERTEX", 8, "0", 10, 0, 20, 0,
        0, "VERTEX", 8, "0", 10, 4, 20, 0,
        0, "VERTEX", 8, "0", 10, 4, 20, 3,
        0, "SEQEND", 8, "0",
        0, "ENDSEC", 0, "EOF");

    [Fact]
    public void R12EntitiesAreReadIntoTheirClasses()
    {
        using var folder = new TempFolder();
        var path = folder.File("plan.dxf", R12(), Encoding.Latin1);

        var scan = DxfFileFormat.Instance.Scan(path, new FileConnection($"path={path};srs=31256"));

        Assert.Equal(["points", "lines", "polygons", "texts", "inserts"], scan.Classes.Select(c => c.Name));
        Assert.Equal(1, scan.Class("points").Count);
        Assert.Equal(2, scan.Class("lines").Count);
        Assert.Equal(3, scan.Class("polygons").Count);
        Assert.Equal(2, scan.Class("texts").Count);
        Assert.Equal(1, scan.Class("inserts").Count);
        Assert.Equal(1, scan.Skipped["SPLINE"]);
        Assert.Equal(1, scan.Skipped["paper space"]);
        Assert.Equal(31256, FileSpatialReferences.Epsg(scan.Class("points").SpatialReference));

        var connection = new FileConnection(path);
        var point = DxfFileFormat.Instance.Read(path, scan.Class("points"), connection).Single();
        Assert.Equal("A1", point["handle"]);
        Assert.Equal(7, point["color"]);

        var lines = DxfFileFormat.Instance.Read(path, scan.Class("lines"), connection).ToList();
        Assert.Equal(1, lines[0]["color"]);           // BYLAYER from ROADS
        Assert.Equal("DASHED", lines[0]["linetype"]);
        Assert.Equal("DOTTED", lines[1]["linetype"]);
        var arc = Assert.IsAssignableFrom<IPolyline>(lines[1].Shape);   // extrusion (0, 0, -1): x mirrored
        Assert.Equal(-10, arc[0][0].X, 9);
        Assert.Equal(0, arc[0][arc[0].PointCount - 1].X, 9);
        Assert.True(arc[0].PointCount > 10);

        var polygons = DxfFileFormat.Instance.Read(path, scan.Class("polygons"), connection).ToList();
        Assert.Equal(5, polygons[0]["color"]);
        Assert.Equal(-1, polygons[0].Shape.Envelope.MinY, 2);   // the bulge is a half circle below the chord
        Assert.Equal(3, polygons[1]["color"]);                  // a layer that is off has a negative color
        Assert.Equal(90, polygons[1].Shape.Envelope.MinX, 1);
        Assert.Equal(3, Assert.IsAssignableFrom<IPolygon>(polygons[2].Shape)[0].PointCount);

        var texts = DxfFileFormat.Instance.Read(path, scan.Class("texts"), connection).ToList();
        Assert.Equal("Straße", texts[0]["text"]);
        Assert.Equal(2.5, texts[0]["height"]);
        Assert.Equal(30.0, texts[0]["rotation"]);
        Assert.Equal("Grüße\nWorld", texts[1]["text"]);

        var insert = DxfFileFormat.Instance.Read(path, scan.Class("inserts"), connection).Single();
        Assert.Equal("TREE", insert["block"]);
        Assert.Equal("Oak", insert["SPECIES"]);
        Assert.Equal(2.0, insert["scale_x"]);
        Assert.Equal(45.0, insert["rotation"]);
    }

    [Fact]
    public void BinaryDxfAndDwgAreRefused()
    {
        using var folder = new TempFolder();
        var binary = folder.File("binary.dxf", "AutoCAD Binary DXF\r\n\u001a\0");
        var dwg = folder.File("drawing.dxf", "AC1032\0\0\0\0");

        Assert.Throws<NotSupportedException>(() => DxfFileFormat.Instance.Scan(binary, new FileConnection(binary)));
        Assert.Throws<NotSupportedException>(() => DxfFileFormat.Instance.Scan(dwg, new FileConnection(dwg)));
    }

    [Fact]
    public void Utf8FromR2007On()
    {
        using var folder = new TempFolder();
        var path = folder.File("utf8.dxf", Dxf(
            0, "SECTION", 2, "HEADER", 9, "$ACADVER", 1, "AC1032", 0, "ENDSEC",
            0, "SECTION", 2, "ENTITIES",
            0, "TEXT", 8, "Gebäude", 10, 0, 20, 0, 40, 1, 1, "Łódź",
            0, "ENDSEC", 0, "EOF"));

        var scan = DxfFileFormat.Instance.Scan(path, new FileConnection(path));
        var text = DxfFileFormat.Instance.Read(path, scan.Class("texts"), new FileConnection(path)).Single();

        Assert.Equal("Łódź", text["text"]);
        Assert.Equal("Gebäude", text["layer"]);
    }

    [Fact]
    public void WrittenR2000IsReadBack()
    {
        using var folder = new TempFolder();
        var fields = TestFeatures.Fields(new Field("layer", FieldType.String, 50), new Field("color", FieldType.integer), new Field("name", FieldType.String, 50));
        var square = new Polygon(new Ring([new Point(0, 0), new Point(10, 0), new Point(10, 10), new Point(0, 10), new Point(0, 0)]));
        square.AddRing(new Hole([new Point(2, 2), new Point(4, 2), new Point(4, 4)]));
        using (var writer = DxfFileFormat.Instance.CreateWriter(folder.Path, "parcels", new GeometryDef(GeometryType.Polygon), fields))
        {
            writer.Write(TestFeatures.Feature(square, ("layer", "Gebäude"), ("color", 3), ("name", "x")));
            writer.Write(TestFeatures.Feature(new Point(5, 5), ("layer", null), ("color", 999), ("name", "y")));
            writer.Close();
        }

        var path = Path.Combine(folder.Path, "parcels.dxf");
        var bytes = File.ReadAllBytes(path);
        Assert.All(bytes, b => Assert.True(b < 128));
        var text = Encoding.ASCII.GetString(bytes);
        Assert.Contains("AC1015", text);
        Assert.Contains("Geb\\U+00E4ude", text);
        Assert.False(File.Exists(path + ".entities.tmp"));

        var scan = DxfFileFormat.Instance.Scan(path, new FileConnection(path));
        Assert.Empty(scan.Skipped);
        var polygons = DxfFileFormat.Instance.Read(path, scan.Class("polygons"), new FileConnection(path)).ToList();
        Assert.Equal(2, polygons.Count);   // each ring a closed polyline
        Assert.All(polygons, p => Assert.Equal("Gebäude", p["layer"]));
        Assert.All(polygons, p => Assert.Equal(3, p["color"]));
        Assert.Equal(4, Assert.IsAssignableFrom<IPolygon>(polygons[0].Shape)[0].PointCount);

        var point = DxfFileFormat.Instance.Read(path, scan.Class("points"), new FileConnection(path)).Single();
        Assert.Equal("parcels", point["layer"]);   // the class name, without a layer of its own
        Assert.Equal(7, point["color"]);            // an invalid color is BYLAYER
    }
}
