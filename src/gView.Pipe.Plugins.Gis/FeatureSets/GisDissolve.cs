using gView.Pipe.Abstraction;
using SpatialNET;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// Dissolve over a feature set, feature by feature (gView ADR 0006). Each group keeps its aggregates, a block of
/// geometries and the unions of the blocks before; a full block is united at once. So the memory holds the results
/// and the open blocks, never all input geometries. When the features come sorted by the group fields, a group ends
/// when the next one starts and goes out right away.
/// </summary>
internal sealed class GisDissolve
{
    /// <summary>Geometries united at once; also the number of block unions united again.</summary>
    public const int BlockSize = 1000;

    /// <summary>Geometries in the open blocks of all groups before the blocks are united early.</summary>
    public const int MaxBuffered = 100_000;

    private readonly IReadOnlyList<string> _groupBy;
    private readonly IReadOnlyList<(string Name, string Function, string? Field)> _aggregates;
    private readonly int? _srs;
    private readonly Dictionary<string, Group> _groups = new();
    private readonly HashSet<string> _closed = new();
    private Group? _current;
    private long _buffered;

    public GisDissolve(IReadOnlyList<string> groupBy, IReadOnlyList<(string Name, string Function, string? Field)> aggregates, int? srs)
    {
        _groupBy = groupBy;
        _aggregates = aggregates;
        _srs = srs;
    }

    public int Groups { get; private set; }

    /// <summary>Adds a feature in any order; the groups come out with <see cref="Finish"/>.</summary>
    public void Add(JsonObject properties, JsonNode? id, IGeometry2D? geometry)
    {
        var key = Key(properties, id);
        if (!_groups.TryGetValue(key, out var group))
        {
            _groups[key] = group = NewGroup(properties, id);
        }
        Add(group, properties, id, geometry);
    }

    /// <summary>
    /// Adds a feature of input sorted by the group fields; returns the group that ended with it, or null.
    /// A group that comes again after it ended means the source sorts differently than the values compare
    /// (e.g. without case): <see cref="OutOfOrderException"/>.
    /// </summary>
    public GisFeature? AddSorted(JsonObject properties, JsonNode? id, IGeometry2D? geometry)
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
            _current = NewGroup(properties, id);
            _current.Key = key;
        }
        Add(_current, properties, id, geometry);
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

    private Group NewGroup(JsonObject properties, JsonNode? id)
    {
        Groups++;
        var group = new Group { Aggregates = _aggregates.Select(a => new Accumulator(a.Function, a.Field)).ToArray() };
        foreach (var field in _groupBy)
        {
            group.Properties[field] = Value(properties, id, field)?.DeepClone();
        }
        return group;
    }

    private void Add(Group group, JsonObject properties, JsonNode? id, IGeometry2D? geometry)
    {
        foreach (var aggregate in group.Aggregates)
        {
            aggregate.Add(aggregate.Field is null ? null : Value(properties, id, aggregate.Field));
        }
        if (geometry is null)
        {
            return;
        }

        group.Block.Add(geometry);
        _buffered++;
        if (group.Block.Count >= BlockSize)
        {
            Flush(group);
        }
        else if (_buffered > MaxBuffered)
        {
            // many groups with open blocks: unite them all early
            foreach (var other in _groups.Values.Where(g => g.Block.Count > 1))
            {
                Flush(other);
            }
            if (_current is { Block.Count: > 1 })
            {
                Flush(_current);
            }
        }
    }

    private void Flush(Group group)
    {
        _buffered -= group.Block.Count;
        group.Partials.Add(group.Block.UnionAll(factory: GisSpatial.Factory));
        group.Block.Clear();
        if (group.Partials.Count >= BlockSize)
        {
            var united = group.Partials.UnionAll(factory: GisSpatial.Factory);
            group.Partials.Clear();
            group.Partials.Add(united);
        }
    }

    private GisFeature? Result(Group group)
    {
        _buffered -= group.Block.Count;
        var all = group.Partials.Concat(group.Block).ToList();
        group.Partials.Clear();
        group.Block.Clear();
        if (all.Count == 0)
        {
            return null;   // as with items: a group without geometry is left out
        }

        var properties = group.Properties;
        for (var i = 0; i < _aggregates.Count; i++)
        {
            properties[_aggregates[i].Name] = group.Aggregates[i].Result();
        }
        var geometry = all.UnionAll(factory: GisSpatial.Factory);
        return GisSpatial.IsEmpty(geometry) ? null : new GisFeature { Properties = properties, Srs = _srs, Wkb = GisFeature.ToWkb(geometry) };
    }

    // a property; "id" is the object id when there is no property of that name
    static private JsonNode? Value(JsonObject properties, JsonNode? id, string field)
        => properties[field] ?? (field.Equals("id", StringComparison.OrdinalIgnoreCase) ? id : null);

    private sealed class Group
    {
        public string Key { get; set; } = "";
        public JsonObject Properties { get; } = new();
        public Accumulator[] Aggregates { get; init; } = [];
        public List<IGeometry2D> Block { get; } = new();
        public List<IGeometry2D> Partials { get; } = new();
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
