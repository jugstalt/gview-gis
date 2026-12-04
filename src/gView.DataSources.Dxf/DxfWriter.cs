using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using System.Globalization;
using System.Text;

namespace gView.DataSources.Dxf;

/// <summary>
/// Writes an ASCII DXF R2000 (AC1015) with the tables, blocks and objects AutoCAD needs (ADR 0012): points as POINT,
/// lines as LWPOLYLINE, each ring of a polygon as closed LWPOLYLINE. The layer comes from the field <c>layer</c>, else
/// it is the name of the class; the color from <c>color</c> (1 to 255), else BYLAYER. Characters beyond ASCII are
/// written as <c>\U+XXXX</c>. The entities go into a temporary file first, because the layer table before them lists
/// every layer.
/// </summary>
internal sealed class DxfWriter : IFileClassWriter
{
    // fixed handles of the tables, blocks and objects; the entities start after them
    private const int BlockRecordTable = 0x1, LayerTable = 0x2, StyleTable = 0x3, LinetypeTable = 0x5, ViewTable = 0x6,
        UcsTable = 0x7, VportTable = 0x8, AppIdTable = 0x9, DimStyleTable = 0xA, RootDictionary = 0xC, GroupDictionary = 0xD,
        StyleStandard = 0x11, AppIdAcad = 0x12, LinetypeByBlock = 0x14, LinetypeByLayer = 0x15, LinetypeContinuous = 0x16,
        PaperSpaceRecord = 0x1B, PaperSpaceBlock = 0x1C, PaperSpaceEnd = 0x1D, ModelSpaceRecord = 0x1F, ModelSpaceBlock = 0x20,
        ModelSpaceEnd = 0x21, DimStyleStandard = 0x27, VportActive = 0x29, FirstFree = 0x100;

    private readonly string _name;
    private readonly string? _layerField;
    private readonly string? _colorField;
    private readonly string _temporary;
    private readonly StreamWriter _entities;
    private readonly List<string> _layers = ["0"];
    private double _minX = double.MaxValue, _minY = double.MaxValue, _maxX = double.MinValue, _maxY = double.MinValue;
    private int _handle = FirstFree;
    private bool _closed;

    public DxfWriter(string path, string name, IFieldCollection fields)
    {
        Path = path;
        _name = LayerName(name);
        var values = FileValues.ValueFields(fields);
        _layerField = values.FirstOrDefault(f => f.name.Equals(DxfReader.LayerField, StringComparison.OrdinalIgnoreCase))?.name;
        _colorField = values.FirstOrDefault(f => f.name.Equals(DxfReader.ColorField, StringComparison.OrdinalIgnoreCase))?.name;
        if (File.Exists(path))
        {
            throw new IOException($"{System.IO.Path.GetFileName(path)} exists");
        }
        _temporary = path + ".entities.tmp";
        _entities = new StreamWriter(_temporary, false, Encoding.ASCII) { NewLine = "\r\n" };
    }

    public string Path { get; }

    public void Write(IFeature feature)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (feature.Shape is not { } shape)
        {
            return;
        }
        var layer = _layerField is not null && FileValues.Format(feature[_layerField]) is { Length: > 0 } value ? LayerName(value) : _name;
        if (!_layers.Contains(layer, StringComparer.OrdinalIgnoreCase))
        {
            _layers.Add(layer);
        }
        var color = _colorField is not null && feature[_colorField] is { } c && int.TryParse(FileValues.Format(c), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                    && number is >= 1 and <= 255 ? number : (int?)null;
        WriteGeometry(shape, layer, color);
    }

    private void WriteGeometry(IGeometry geometry, string layer, int? color)
    {
        switch (geometry)
        {
            case IPoint point:
                Entity("POINT", layer, color, "AcDbPoint");
                Point(10, point.X, point.Y);
                Group(30, "0.0");
                break;
            case IMultiPoint multiPoint:
                for (var i = 0; i < multiPoint.PointCount; i++)
                {
                    WriteGeometry(multiPoint[i], layer, color);
                }
                break;
            case IPolyline polyline:
                for (var i = 0; i < polyline.PathCount; i++)
                {
                    LwPolyline(polyline[i], false, layer, color);
                }
                break;
            case IPolygon polygon:
                for (var i = 0; i < polygon.RingCount; i++)
                {
                    LwPolyline(polygon[i], true, layer, color);
                }
                break;
            case IAggregateGeometry aggregate:
                for (var i = 0; i < aggregate.GeometryCount; i++)
                {
                    WriteGeometry(aggregate[i], layer, color);
                }
                break;
        }
    }

    private void LwPolyline(IPointCollection points, bool closed, string layer, int? color)
    {
        var list = Enumerable.Range(0, points.PointCount).Select(i => points[i]).ToList();
        if (closed && list.Count > 1 && list[0].X == list[^1].X && list[0].Y == list[^1].Y)
        {
            list.RemoveAt(list.Count - 1);
        }
        if (list.Count < 2)
        {
            return;
        }
        Entity("LWPOLYLINE", layer, color, "AcDbPolyline");
        Group(90, list.Count.ToString(CultureInfo.InvariantCulture));
        Group(70, closed ? "1" : "0");
        Group(43, "0.0");
        foreach (var point in list)
        {
            Point(10, point.X, point.Y);
        }
    }

    private void Entity(string type, string layer, int? color, string subclass)
    {
        Group(0, type);
        Group(5, Hex(_handle++));
        Group(330, Hex(ModelSpaceRecord));
        Group(100, "AcDbEntity");
        Group(8, Escape(layer));
        if (color is { } c)
        {
            Group(62, c.ToString(CultureInfo.InvariantCulture));
        }
        Group(100, subclass);
    }

    private void Point(int code, double x, double y)
    {
        Group(code, N(x));
        Group(code + 10, N(y));
        _minX = Math.Min(_minX, x);
        _minY = Math.Min(_minY, y);
        _maxX = Math.Max(_maxX, x);
        _maxY = Math.Max(_maxY, y);
    }

    private void Group(int code, string value) => Group(_entities, code, value);

    static private void Group(TextWriter writer, int code, string value)
    {
        writer.WriteLine(code.ToString(CultureInfo.InvariantCulture).PadLeft(3));
        writer.WriteLine(value);
    }

    public void Close()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        _entities.Dispose();
        try
        {
            using var output = new StreamWriter(Path, false, Encoding.ASCII) { NewLine = "\r\n" };
            var layerHandles = _layers.Select(_ => _handle++).ToList();
            WriteHead(output, layerHandles);
            using (var entities = new StreamReader(_temporary, Encoding.ASCII))
            {
                var buffer = new char[81920];
                int read;
                while ((read = entities.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, read);
                }
            }
            WriteTail(output);
        }
        finally
        {
            File.Delete(_temporary);
        }
    }

    private void WriteHead(TextWriter w, List<int> layerHandles)
    {
        var empty = _minX > _maxX;
        var (minX, minY, maxX, maxY) = empty ? (0.0, 0.0, 0.0, 0.0) : (_minX, _minY, _maxX, _maxY);

        void G(int code, string value) => Group(w, code, value);
        void Table(string name, int handle, int count)
        {
            G(0, "TABLE"); G(2, name); G(5, Hex(handle)); G(330, "0"); G(100, "AcDbSymbolTable"); G(70, count.ToString(CultureInfo.InvariantCulture));
        }
        void Record(string type, int handle, int owner, string subclass, string name)
        {
            G(0, type); G(5, Hex(handle)); G(330, Hex(owner)); G(100, "AcDbSymbolTableRecord"); G(100, subclass); G(2, name); G(70, "0");
        }
        void Linetype(int handle, string name, string description)
        {
            Record("LTYPE", handle, LinetypeTable, "AcDbLinetypeTableRecord", name);
            G(3, description); G(72, "65"); G(73, "0"); G(40, "0.0");
        }

        G(0, "SECTION"); G(2, "HEADER");
        G(9, "$ACADVER"); G(1, "AC1015");
        G(9, "$DWGCODEPAGE"); G(3, "ANSI_1252");
        G(9, "$INSBASE"); G(10, "0.0"); G(20, "0.0"); G(30, "0.0");
        G(9, "$EXTMIN"); G(10, N(minX)); G(20, N(minY)); G(30, "0.0");
        G(9, "$EXTMAX"); G(10, N(maxX)); G(20, N(maxY)); G(30, "0.0");
        G(9, "$HANDSEED"); G(5, Hex(_handle));
        G(0, "ENDSEC");

        G(0, "SECTION"); G(2, "CLASSES"); G(0, "ENDSEC");

        G(0, "SECTION"); G(2, "TABLES");

        Table("VPORT", VportTable, 1);
        Record("VPORT", VportActive, VportTable, "AcDbViewportTableRecord", "*Active");
        var (width, height) = (Math.Max(maxX - minX, 1), Math.Max(maxY - minY, 1));
        G(10, "0.0"); G(20, "0.0"); G(11, "1.0"); G(21, "1.0");
        G(12, N((minX + maxX) / 2)); G(22, N((minY + maxY) / 2));
        G(13, "0.0"); G(23, "0.0"); G(14, "1.0"); G(24, "1.0"); G(15, "1.0"); G(25, "1.0");
        G(16, "0.0"); G(26, "0.0"); G(36, "1.0"); G(17, "0.0"); G(27, "0.0"); G(37, "0.0");
        G(40, N(Math.Max(height, width / 1.5) * 1.1)); G(41, "1.5"); G(42, "50.0"); G(43, "0.0"); G(44, "0.0");
        G(50, "0.0"); G(51, "0.0"); G(71, "0"); G(72, "100"); G(73, "1"); G(74, "3"); G(75, "0"); G(76, "0"); G(77, "0"); G(78, "0");
        G(0, "ENDTAB");

        Table("LTYPE", LinetypeTable, 3);
        Linetype(LinetypeByBlock, "ByBlock", "");
        Linetype(LinetypeByLayer, "ByLayer", "");
        Linetype(LinetypeContinuous, "Continuous", "Solid line");
        G(0, "ENDTAB");

        Table("LAYER", LayerTable, _layers.Count);
        for (var i = 0; i < _layers.Count; i++)
        {
            Record("LAYER", layerHandles[i], LayerTable, "AcDbLayerTableRecord", Escape(_layers[i]));
            G(62, "7"); G(6, "Continuous"); G(370, "-3");
        }
        G(0, "ENDTAB");

        Table("STYLE", StyleTable, 1);
        Record("STYLE", StyleStandard, StyleTable, "AcDbTextStyleTableRecord", "Standard");
        G(40, "0.0"); G(41, "1.0"); G(50, "0.0"); G(71, "0"); G(42, "2.5"); G(3, "txt"); G(4, "");
        G(0, "ENDTAB");

        Table("VIEW", ViewTable, 0);
        G(0, "ENDTAB");

        Table("UCS", UcsTable, 0);
        G(0, "ENDTAB");

        Table("APPID", AppIdTable, 1);
        Record("APPID", AppIdAcad, AppIdTable, "AcDbRegAppTableRecord", "ACAD");
        G(0, "ENDTAB");

        Table("DIMSTYLE", DimStyleTable, 1);
        G(100, "AcDbDimStyleTable");
        G(0, "DIMSTYLE"); G(105, Hex(DimStyleStandard)); G(330, Hex(DimStyleTable));
        G(100, "AcDbSymbolTableRecord"); G(100, "AcDbDimStyleTableRecord"); G(2, "Standard"); G(70, "0");
        G(0, "ENDTAB");

        Table("BLOCK_RECORD", BlockRecordTable, 2);
        Record("BLOCK_RECORD", ModelSpaceRecord, BlockRecordTable, "AcDbBlockTableRecord", "*Model_Space");
        Record("BLOCK_RECORD", PaperSpaceRecord, BlockRecordTable, "AcDbBlockTableRecord", "*Paper_Space");
        G(0, "ENDTAB");

        G(0, "ENDSEC");

        G(0, "SECTION"); G(2, "BLOCKS");
        foreach (var (record, block, end, name, paper) in new[]
                 {
                     (ModelSpaceRecord, ModelSpaceBlock, ModelSpaceEnd, "*Model_Space", false),
                     (PaperSpaceRecord, PaperSpaceBlock, PaperSpaceEnd, "*Paper_Space", true)
                 })
        {
            G(0, "BLOCK"); G(5, Hex(block)); G(330, Hex(record)); G(100, "AcDbEntity");
            if (paper)
            {
                G(67, "1");
            }
            G(8, "0"); G(100, "AcDbBlockBegin"); G(2, name); G(70, "0"); G(10, "0.0"); G(20, "0.0"); G(30, "0.0"); G(3, name); G(1, "");
            G(0, "ENDBLK"); G(5, Hex(end)); G(330, Hex(record)); G(100, "AcDbEntity");
            if (paper)
            {
                G(67, "1");
            }
            G(8, "0"); G(100, "AcDbBlockEnd");
        }
        G(0, "ENDSEC");

        G(0, "SECTION"); G(2, "ENTITIES");
    }

    static private void WriteTail(TextWriter w)
    {
        void G(int code, string value) => Group(w, code, value);
        G(0, "ENDSEC");
        G(0, "SECTION"); G(2, "OBJECTS");
        G(0, "DICTIONARY"); G(5, Hex(RootDictionary)); G(330, "0"); G(100, "AcDbDictionary"); G(281, "1");
        G(3, "ACAD_GROUP"); G(350, Hex(GroupDictionary));
        G(0, "DICTIONARY"); G(5, Hex(GroupDictionary)); G(330, Hex(RootDictionary)); G(100, "AcDbDictionary"); G(281, "1");
        G(0, "ENDSEC");
        G(0, "EOF");
    }

    public void Dispose() => Close();

    static private string Hex(int handle) => handle.ToString("X", CultureInfo.InvariantCulture);

    static private string N(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.') || text.Contains('E') ? text : text + ".0";
    }

    /// <summary>A layer name without the characters DXF forbids in names.</summary>
    static private string LayerName(string name)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Trim())
        {
            builder.Append("<>/\\\":;?*|=`,".Contains(c) || char.IsControl(c) ? '_' : c);
        }
        return builder.Length == 0 ? "0" : builder.ToString();
    }

    /// <summary>Text as ASCII: other characters as <c>\U+XXXX</c>.</summary>
    static private string Escape(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= ' ' and <= '~')
            {
                builder.Append(c);
            }
            else if (char.IsSurrogate(c))
            {
                builder.Append('?');
            }
            else if (!char.IsControl(c))
            {
                builder.Append("\\U+").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
        }
        return builder.ToString();
    }
}
