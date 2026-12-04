using gView.Pipe.Abstraction;
using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// The file of a feature set in the binary store of an execution (gView ADR 0006). It lives only as long as the run,
/// so the format is internal: a header ("GPFS", version), then per feature a marker byte, the id and the properties as
/// UTF-8 JSON, the srs (0 = none) and the WKB of the geometry (length 0 = none); a 0 byte ends the file.
/// </summary>
static internal class GisFeatureFile
{
    static private readonly byte[] Magic = "GPFS"u8.ToArray();
    private const byte Version = 1;
    private const byte FeatureMarker = 1;
    private const byte EndMarker = 0;

    internal sealed class Writer : IDisposable
    {
        private readonly BinaryWriter _writer;
        private readonly ArrayBufferWriter<byte> _json = new();
        private readonly Utf8JsonWriter _jsonWriter;
        private double _minX = double.PositiveInfinity, _minY = double.PositiveInfinity, _maxX = double.NegativeInfinity, _maxY = double.NegativeInfinity;
        private readonly HashSet<int> _srs = new();

        private readonly BufferedStream _buffered;

        /// <param name="stream">The stream of the binary; it stays open, the binary store owns it.</param>
        public Writer(Stream stream)
        {
            _buffered = new BufferedStream(stream, 1 << 16);
            _writer = new BinaryWriter(_buffered, Encoding.UTF8, leaveOpen: true);
            _jsonWriter = new Utf8JsonWriter(_json);
            _writer.Write(Magic);
            _writer.Write(Version);
        }

        public long Count { get; private set; }

        /// <summary>The common srs of the features; null when they have none or several.</summary>
        public int? Srs => _srs.Count == 1 ? _srs.First() : null;

        /// <summary>[minx, miny, maxx, maxy] of all geometries, or null.</summary>
        public double[]? BoundingBox => double.IsFinite(_minX) ? [_minX, _minY, _maxX, _maxY] : null;

        public void Add(GisFeature feature)
        {
            _writer.Write(FeatureMarker);
            WriteJson(feature.Id);
            WriteJson(feature.Properties);
            _writer.Write(feature.Srs ?? 0);
            if (feature.Srs is { } srs)
            {
                _srs.Add(srs);
            }
            var wkb = feature.Wkb ?? [];
            _writer.Write7BitEncodedInt(wkb.Length);
            _writer.Write(wkb);
            if (wkb.Length > 0)
            {
                WkbBounds.Extend(wkb, ref _minX, ref _minY, ref _maxX, ref _maxY);
            }
            Count++;
        }

        /// <summary>Writes the end of the file.</summary>
        public void Finish()
        {
            _writer.Write(EndMarker);
            _writer.Flush();
            _buffered.Flush();
        }

        private void WriteJson(JsonNode? node)
        {
            _json.ResetWrittenCount();
            _jsonWriter.Reset();
            if (node is null)
            {
                _jsonWriter.WriteNullValue();
            }
            else
            {
                node.WriteTo(_jsonWriter);
            }
            _jsonWriter.Flush();
            _writer.Write7BitEncodedInt(_json.WrittenCount);
            _writer.Write(_json.WrittenSpan);
        }

        public void Dispose()
        {
            _jsonWriter.Dispose();
            _writer.Dispose();
        }
    }

    internal sealed class Reader : IDisposable
    {
        private readonly BinaryReader _reader;
        private byte[] _buffer = new byte[1024];

        public Reader(Stream stream)
        {
            _reader = new BinaryReader(new BufferedStream(stream, 1 << 16), Encoding.UTF8, leaveOpen: false);
            var magic = _reader.ReadBytes(Magic.Length);
            if (!magic.AsSpan().SequenceEqual(Magic))
            {
                throw new PipeException("The binary is not the file of a feature set");
            }
            var version = _reader.ReadByte();
            if (version != Version)
            {
                throw new PipeException($"The file of the feature set has version {version}; this plugin reads version {Version}");
            }
        }

        /// <summary>The next feature, or null at the end.</summary>
        public GisFeature? Next()
        {
            var marker = _reader.ReadByte();
            if (marker == EndMarker)
            {
                return null;
            }
            if (marker != FeatureMarker)
            {
                throw new PipeException("The file of the feature set is damaged");
            }

            var id = ReadJson();
            var properties = ReadJson() as JsonObject ?? new JsonObject();
            var srs = _reader.ReadInt32();
            var wkbLength = _reader.Read7BitEncodedInt();
            var wkb = wkbLength > 0 ? _reader.ReadBytes(wkbLength) : null;
            return new GisFeature { Id = id, Properties = properties, Srs = srs > 0 ? srs : null, Wkb = wkb };
        }

        private JsonNode? ReadJson()
        {
            var length = _reader.Read7BitEncodedInt();
            if (_buffer.Length < length)
            {
                _buffer = new byte[Math.Max(length, _buffer.Length * 2)];
            }
            _reader.BaseStream.ReadExactly(_buffer, 0, length);
            return JsonNode.Parse(_buffer.AsSpan(0, length));
        }

        public void Dispose() => _reader.Dispose();
    }

    /// <summary>The bounding box of WKB (ISO and extended, 2D to 4D) without building a geometry.</summary>
    static internal class WkbBounds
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
                    throw new PipeException($"WKB geometry type {type} is not supported in a feature set");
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
}
