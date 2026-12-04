using gView.Pipe.Abstraction;
using System.Buffers.Binary;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>The bounding box of WKB (ISO and extended, 2D to 4D) without building a geometry.</summary>
static internal class GisWkb
{
    static public void Extend(ReadOnlySpan<byte> wkb, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        var position = 0;
        Scan(wkb, ref position, ref minX, ref minY, ref maxX, ref maxY);
    }

    /// <summary>
    /// The WKB of each part of a multi geometry (multipoint, multilinestring, multipolygon or collection): every part is
    /// a geometry of its own with byte order and type. Any other geometry is its only part.
    /// </summary>
    static public List<byte[]> Parts(byte[] wkb)
    {
        var position = 0;
        var littleEndian = wkb[position++] == 1;
        var type = UInt(wkb, ref position, littleEndian);
        if ((type & 0xE0000000) != 0)
        {
            if ((type & 0x20000000) != 0)
            {
                position += 4;   // srid
            }
            type &= 0x1FFFFFFF;
        }
        else
        {
            type %= 1000;
        }
        if (type is not (4 or 5 or 6 or 7))
        {
            return [wkb];
        }

        var count = UInt(wkb, ref position, littleEndian);
        var parts = new List<byte[]>((int)count);
        double minX = 0, minY = 0, maxX = 0, maxY = 0;
        for (var i = 0; i < count; i++)
        {
            var start = position;
            Scan(wkb, ref position, ref minX, ref minY, ref maxX, ref maxY);
            parts.Add(wkb[start..position]);
        }
        return parts;
    }

    static private void Scan(ReadOnlySpan<byte> wkb, ref int position, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        var littleEndian = wkb[position++] == 1;
        var type = UInt(wkb, ref position, littleEndian);
        var dimensions = 2;
        if ((type & 0xE0000000) != 0)
        {
            // extended WKB (PostGIS): flags for Z, M and srid
            dimensions += ((type & 0x80000000) != 0 ? 1 : 0) + ((type & 0x40000000) != 0 ? 1 : 0);
            if ((type & 0x20000000) != 0)
            {
                position += 4;
            }
            type &= 0x1FFFFFFF;
        }
        else
        {
            // ISO WKB: 1000 Z, 2000 M, 3000 ZM
            dimensions += (type / 1000) switch { 1 or 2 => 1, 3 => 2, _ => 0 };
            type %= 1000;
        }

        switch (type)
        {
            case 1:
                Point(wkb, ref position, littleEndian, dimensions, ref minX, ref minY, ref maxX, ref maxY);
                break;
            case 2:
                Points(wkb, ref position, littleEndian, dimensions, ref minX, ref minY, ref maxX, ref maxY);
                break;
            case 3:
                var rings = UInt(wkb, ref position, littleEndian);
                for (var i = 0; i < rings; i++)
                {
                    Points(wkb, ref position, littleEndian, dimensions, ref minX, ref minY, ref maxX, ref maxY);
                }
                break;
            case 4 or 5 or 6 or 7:
                var parts = UInt(wkb, ref position, littleEndian);
                for (var i = 0; i < parts; i++)
                {
                    Scan(wkb, ref position, ref minX, ref minY, ref maxX, ref maxY);
                }
                break;
            default:
                throw new PipeException($"WKB geometry type {type} is not supported in a record set");
        }
    }

    static private void Points(ReadOnlySpan<byte> wkb, ref int position, bool littleEndian, int dimensions, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        var count = UInt(wkb, ref position, littleEndian);
        for (var i = 0; i < count; i++)
        {
            Point(wkb, ref position, littleEndian, dimensions, ref minX, ref minY, ref maxX, ref maxY);
        }
    }

    static private void Point(ReadOnlySpan<byte> wkb, ref int position, bool littleEndian, int dimensions, ref double minX, ref double minY, ref double maxX, ref double maxY)
    {
        var x = Double(wkb, position, littleEndian);
        var y = Double(wkb, position + 8, littleEndian);
        position += 8 * dimensions;
        if (double.IsNaN(x) || double.IsNaN(y))
        {
            return;   // an empty point
        }
        minX = Math.Min(minX, x);
        minY = Math.Min(minY, y);
        maxX = Math.Max(maxX, x);
        maxY = Math.Max(maxY, y);
    }

    static private uint UInt(ReadOnlySpan<byte> wkb, ref int position, bool littleEndian)
    {
        var value = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(wkb[position..]) : BinaryPrimitives.ReadUInt32BigEndian(wkb[position..]);
        position += 4;
        return value;
    }

    static private double Double(ReadOnlySpan<byte> wkb, int position, bool littleEndian)
        => littleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(wkb[position..]) : BinaryPrimitives.ReadDoubleBigEndian(wkb[position..]);
}
