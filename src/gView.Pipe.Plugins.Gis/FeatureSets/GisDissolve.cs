using gView.Pipe.Abstraction;
using SpatialNET;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// Dissolve over a record set, feature by feature (gView ADR 0006, 0007, gview-pipe ADR 0049). Each group keeps its aggregates and the WKB
/// of its geometries with a key along a Morton curve of their centres. A group is united when it ends (sorted input),
/// at the end, or early when the buffered WKB of all groups passes <see cref="MaxBufferedBytes"/>: sorted by the key,
/// so neighbours meet, in blocks of <see cref="BlockSize"/> and then <see cref="Fanout"/> results at a time, on all threads. All
/// unions use one grid, so the borders the blocks share cancel in SpatialNET before the overlay (SpatialNET ADR 0056).
/// </summary>
internal sealed class GisDissolve
{
    /// <summary>Geometries united in one call at the first level.</summary>
    public const int BlockSize = 1000;

    /// <summary>Results united in one call at the levels above.</summary>
    public const int Fanout = 16;

    /// <summary>WKB of all groups held before the largest group is united early.</summary>
    public const long MaxBufferedBytes = 512L * 1024 * 1024;

    private readonly IReadOnlyList<string> _groupBy;
    private readonly IReadOnlyList<(string Name, string Function, string? Field)> _aggregates;
    private readonly int? _srs;
    private readonly int _threads;
    private readonly Dictionary<string, Group> _groups = new();
    private readonly HashSet<string> _closed = new();
    private Group? _current;
    private long _buffered;
    private MortonFrame? _frame;
    private double? _gridSize;

    /// <param name="threads">Unions at the same time; 0 takes the number of processors.</param>
    public GisDissolve(IReadOnlyList<string> groupBy, IReadOnlyList<(string Name, string Function, string? Field)> aggregates, int? srs, int threads = 0)
    {
        _groupBy = groupBy;
        _aggregates = aggregates;
        _srs = srs;
        _threads = threads > 0 ? threads : Environment.ProcessorCount;
    }

    public int Groups { get; private set; }

    /// <summary>Told when a group is united, e.g. "Uniting 761,167 geometries of Wald".</summary>
    public Action<string>? Uniting { get; set; }

    /// <summary>Told about every level of the cascade, for measurements.</summary>
    public Action<string>? Diagnostics { get; set; }

    /// <summary>Adds a feature in any order; the groups come out with <see cref="Finish"/>.</summary>
    public void Add(JsonObject properties, JsonNode? id, byte[]? wkb)
    {
        var key = Key(properties, id);
        if (!_groups.TryGetValue(key, out var group))
        {
            _groups[key] = group = NewGroup(properties, id, key);
        }
        Add(group, properties, id, wkb);
    }

    /// <summary>
    /// Adds a feature of input sorted by the group fields; returns the group that ended with it, or null.
    /// A group that comes again after it ended means the source sorts differently than the values compare
    /// (e.g. without case): <see cref="OutOfOrderException"/>.
    /// </summary>
    public GisFeature? AddSorted(JsonObject properties, JsonNode? id, byte[]? wkb)
    {
        var key = Key(properties, id);
        GisFeature? ended = null;
        if (_current is null || _current.Key != key)
        {
            if (_closed.Contains(key))
            {
                throw new OutOfOrderException();
            }
            if (_current is not null)
            {
                _closed.Add(_current.Key);
                ended = Result(_current);
            }
            _current = NewGroup(properties, id, key);
        }
        Add(_current, properties, id, wkb);
        return ended;
    }

    /// <summary>The groups not out yet.</summary>
    public IEnumerable<GisFeature> Finish()
    {
        if (_current is not null)
        {
            var current = _current;
            _current = null;
            if (Result(current) is { } result)
            {
                yield return result;
            }
        }
        foreach (var group in _groups.Values)
        {
            if (Result(group) is { } result)
            {
                yield return result;
            }
        }
        _groups.Clear();
    }

    private string Key(JsonObject properties, JsonNode? id)
        => string.Join("\u001f", _groupBy.Select(g => Value(properties, id, g)?.ToJsonString() ?? "null"));

    private Group NewGroup(JsonObject properties, JsonNode? id, string key)
    {
        Groups++;
        var group = new Group { Key = key, Aggregates = _aggregates.Select(a => new Accumulator(a.Function, a.Field)).ToArray() };
        foreach (var field in _groupBy)
        {
            group.Properties[field] = Value(properties, id, field)?.DeepClone();
        }
        return group;
    }

    private void Add(Group group, JsonObject properties, JsonNode? id, byte[]? wkb)
    {
        foreach (var aggregate in group.Aggregates)
        {
            aggregate.Add(aggregate.Field is null ? null : Value(properties, id, aggregate.Field));
        }
        if (wkb is null || wkb.Length == 0)
        {
            return;
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        GisWkb.Extend(wkb, ref minX, ref minY, ref maxX, ref maxY);
        if (!double.IsFinite(minX))
        {
            return;   // an empty geometry
        }
        _frame ??= new MortonFrame(minX, minY, maxX, maxY);
        // one grid for every union of this dissolve, so the borders of the blocks match exactly
        _gridSize ??= GridSize(Math.Max(Math.Max(Math.Abs(minX), Math.Abs(maxX)), Math.Max(Math.Abs(minY), Math.Abs(maxY))));

        group.Pending.Add((_frame.Key((minX + maxX) / 2, (minY + maxY) / 2), wkb));
        group.PendingBytes += wkb.Length;
        _buffered += wkb.Length;
        if (_buffered > MaxBufferedBytes)
        {
            // the memory is full: unite the group holding most
            var largest = _groups.Values.Append(_current).OfType<Group>().MaxBy(g => g.PendingBytes)!;
            Unite(largest);
        }
    }

    /// <summary>Unites the pending geometries of a group into one more partial result.</summary>
    private void Unite(Group group)
    {
        if (group.Pending.Count == 0)
        {
            return;
        }
        var label = string.Join(", ", group.Properties.Select(p => p.Value?.ToString()).Where(v => !string.IsNullOrEmpty(v)));
        Uniting?.Invoke($"Uniting {group.Pending.Count:N0} geometries" + (label.Length > 0 ? $" of {label}" : ""));

        // neighbours one after the other: their shared borders cancel already in the first blocks
        group.Pending.Sort((a, b) => a.Key.CompareTo(b.Key));
        var wkbs = group.Pending.Select(p => p.Wkb).ToArray();
        _buffered -= group.PendingBytes;
        group.Pending.Clear();
        group.PendingBytes = 0;

        var level = Parallel(Enumerable.Range(0, (wkbs.Length + BlockSize - 1) / BlockSize).ToArray(), block =>
        {
            var geometries = new List<IGeometry2D>(BlockSize);
            for (var i = block * BlockSize; i < Math.Min(wkbs.Length, (block + 1) * BlockSize); i++)
            {
                if (new GisFeature { Wkb = wkbs[i] }.Geometry() is { } geometry)
                {
                    geometries.Add(geometry);
                }
            }
            return geometries.Count == 0 ? null : geometries.UnionAll(factory: GisSpatial.Factory, gridSize: _gridSize);
        });
        if (Cascade(level) is { } united)
        {
            group.Partials.Add(united);
        }
        if (group.Partials.Count >= Fanout)
        {
            // united early several times: keep one result, not many
            group.Partials = Cascade(group.Partials) is { } merged ? [merged] : [];
        }
    }

    /// <summary>Unites results <see cref="Fanout"/> at a time, level by level, keeping neighbours together; null for none.</summary>
    private IGeometry2D? Cascade(List<IGeometry2D> level)
    {
        while (level.Count > 1)
        {
            Diagnostics?.Invoke($"level of {level.Count:N0} results, {level.Sum(g => GisFeature.ToWkb(g)?.Length ?? 0) / 1024:N0} KB");
            var current = level;
            level = Parallel(Enumerable.Range(0, (current.Count + Fanout - 1) / Fanout).ToArray(), chunk =>
            {
                var members = current.Skip(chunk * Fanout).Take(Fanout).ToList();
                return members.Count == 1 ? members[0] : members.UnionAll(factory: GisSpatial.Factory, gridSize: _gridSize);
            });
        }
        return level.Count == 0 ? null : level[0];
    }

    private List<IGeometry2D> Parallel(int[] work, Func<int, IGeometry2D?> unite)
    {
        var results = new IGeometry2D?[work.Length];
        System.Threading.Tasks.Parallel.For(0, work.Length, new ParallelOptions { MaxDegreeOfParallelism = _threads }, i => results[i] = unite(work[i]));
        return results.Where(r => r is not null && !GisSpatial.IsEmpty(r)).Cast<IGeometry2D>().ToList();
    }

    private GisFeature? Result(Group group)
    {
        Unite(group);
        var geometry = Cascade(group.Partials);
        group.Partials.Clear();
        if (geometry is null || GisSpatial.IsEmpty(geometry))
        {
            return null;   // as with items: a group without geometry is left out
        }

        var properties = group.Properties;
        for (var i = 0; i < _aggregates.Count; i++)
        {
            properties[_aggregates[i].Name] = group.Aggregates[i].Result();
        }
        return new GisFeature { Properties = properties, Srs = _srs, Wkb = GisFeature.ToWkb(geometry) };
    }

    /// <summary>
    /// The grid of SpatialNET's automatic choice (about 12 significant digits) for coordinates ten times as large as
    /// the first ones, so it holds for all features of the run.
    /// </summary>
    static internal double GridSize(double maxAbs)
    {
        var exponent = (int)Math.Floor(Math.Log10(Math.Max(maxAbs * 10, 1e-3) * 1e-12));
        return Math.Pow(10, exponent);
    }

    // a property; "id" is the object id when there is no property of that name
    static private JsonNode? Value(JsonObject properties, JsonNode? id, string field)
        => properties[field] ?? (field.Equals("id", StringComparison.OrdinalIgnoreCase) ? id : null);

    private sealed class Group
    {
        public string Key { get; init; } = "";
        public JsonObject Properties { get; } = new();
        public Accumulator[] Aggregates { get; init; } = [];
        public List<(ulong Key, byte[] Wkb)> Pending { get; } = new();
        public long PendingBytes { get; set; }
        public List<IGeometry2D> Partials { get; set; } = new();
    }

    /// <summary>
    /// Morton keys on a grid of cells the size of the first feature, around the first feature: no extent needed in
    /// advance; 2^31 cells to each side.
    /// </summary>
    private sealed class MortonFrame
    {
        private readonly double _originX, _originY, _cell;

        public MortonFrame(double minX, double minY, double maxX, double maxY)
        {
            _originX = (minX + maxX) / 2;
            _originY = (minY + maxY) / 2;
            var size = Math.Max(maxX - minX, maxY - minY);
            _cell = size > 0 && double.IsFinite(size) ? size : 1;
        }

        public ulong Key(double x, double y) => Interleave(Cell(x, _originX)) | Interleave(Cell(y, _originY)) << 1;

        private uint Cell(double value, double origin)
            => (uint)Math.Clamp(Math.Floor((value - origin) / _cell) + int.MaxValue, 0, uint.MaxValue);

        // spreads the 32 bits of v to the even bits of the result
        static private ulong Interleave(uint v)
        {
            ulong x = v;
            x = (x | (x << 16)) & 0x0000FFFF0000FFFFUL;
            x = (x | (x << 8)) & 0x00FF00FF00FF00FFUL;
            x = (x | (x << 4)) & 0x0F0F0F0F0F0F0F0FUL;
            x = (x | (x << 2)) & 0x3333333333333333UL;
            x = (x | (x << 1)) & 0x5555555555555555UL;
            return x;
        }
    }

    /// <summary>count, sum, min, max, avg, first or list of a field, value by value.</summary>
    private sealed class Accumulator(string function, string? fieldName)
    {
        private long _members;
        private long _values;
        private long _numbers;
        private double _sum;
        private double _min = double.PositiveInfinity;
        private double _max = double.NegativeInfinity;
        private JsonNode? _first;
        private bool _hasFirst;
        private JsonArray? _list;

        // not named field: in a property that is the keyword for its backing field
        public string? Field => fieldName;

        public void Add(JsonNode? value)
        {
            _members++;
            if (value is not null)
            {
                _values++;
                if (!_hasFirst)
                {
                    _first = value.DeepClone();
                    _hasFirst = true;
                }
            }
            if (function == "list")
            {
                (_list ??= new JsonArray()).Add(value?.DeepClone());
            }
            if (SpatialAggregateNode.Number(value) is { } number)
            {
                _numbers++;
                _sum += number;
                _min = Math.Min(_min, number);
                _max = Math.Max(_max, number);
            }
        }

        public JsonNode? Result() => function switch
        {
            "count" => fieldName is null ? _members : _values,
            "sum" => _sum,
            "min" => _numbers > 0 ? _min : null,
            "max" => _numbers > 0 ? _max : null,
            "avg" => _numbers > 0 ? _sum / _numbers : null,
            "first" => _first,
            "list" => _list ?? new JsonArray(),
            _ => throw new PipeException($"Unknown aggregate '{function}'")
        };
    }

    /// <summary>The sorted input brought a group again after it had ended.</summary>
    internal sealed class OutOfOrderException : Exception;
}
