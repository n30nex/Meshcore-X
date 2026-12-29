using System.Text;

namespace MC1.Windows.Services.VectorTiles;

/// <summary>A decoded Mapbox Vector Tile (MVT 2.x): named layers of features in tile coordinates.</summary>
public sealed class VectorTile
{
    internal long DecodeBytes { get; set; }
    public Dictionary<string, VectorLayer> Layers { get; } = new(StringComparer.Ordinal);
}

public sealed class VectorLayer(string name, int extent, List<VectorFeature> features)
{
    public string Name { get; } = name;
    public int Extent { get; } = extent;
    public List<VectorFeature> Features { get; } = features;
}

public enum GeometryKind { Unknown = 0, Point = 1, LineString = 2, Polygon = 3 }

public sealed class VectorFeature(GeometryKind kind, Dictionary<string, object> properties, List<List<(float X, float Y)>> parts)
{
    public GeometryKind Kind { get; } = kind;
    public Dictionary<string, object> Properties { get; } = properties;
    /// <summary>Points: one part per point. Lines: one part per line. Polygons: one part per ring.</summary>
    public List<List<(float X, float Y)>> Parts { get; } = parts;

    /// <summary>"Point", "LineString", "Polygon" or the Multi- variants, as MapLibre's ["geometry-type"] reports them.</summary>
    public string GeometryType => Kind switch
    {
        GeometryKind.Point => Parts.Count > 1 ? "MultiPoint" : "Point",
        GeometryKind.LineString => Parts.Count > 1 ? "MultiLineString" : "LineString",
        GeometryKind.Polygon => CountExteriorRings() > 1 ? "MultiPolygon" : "Polygon",
        _ => "Unknown",
    };

    private int CountExteriorRings()
    {
        var n = 0;
        foreach (var ring in Parts) if (SignedArea(ring) > 0) n++;
        return n;
    }

    public static double SignedArea(List<(float X, float Y)> ring)
    {
        double a = 0;
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++) a += (double)ring[j].X * ring[i].Y - (double)ring[i].X * ring[j].Y;
        return a / 2;
    }
}

/// <summary>Minimal protobuf decoder for the MVT schema.</summary>
public static class MvtReader
{
    public static VectorTile Read(ReadOnlySpan<byte> data)
    {
        // The decoder is synchronous. Include its temporary lists in this
        // conservative cache weight instead of walking every feature twice.
        var before = GC.GetAllocatedBytesForCurrentThread();
        var tile = new VectorTile();
        var r = new Pbf(data);
        while (r.Next(out var field, out var wire))
        {
            if (field == 3 && wire == 2)
            {
                var layer = ReadLayer(r.Bytes());
                if (layer is not null) tile.Layers[layer.Name] = layer;
            }
            else r.Skip(wire);
        }
        tile.DecodeBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        return tile;
    }

    private static VectorLayer? ReadLayer(ReadOnlySpan<byte> data)
    {
        var r = new Pbf(data);
        string name = "";
        var extent = 4096;
        var keys = new List<string>();
        var values = new List<object>();
        var rawFeatures = new List<(int Start, int Length)>();
        // Features refer to keys/values that may come after them, so collect first and decode afterwards.
        // Store offsets into the input. Neither this layer nor its feature payload needs a copy.
        while (r.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 2: name = Encoding.UTF8.GetString(r.Bytes()); break;
                case 2 when wire == 2:
                    rawFeatures.Add(r.BytesRange());
                    break;
                case 3 when wire == 2: keys.Add(Encoding.UTF8.GetString(r.Bytes())); break;
                case 4 when wire == 2: values.Add(ReadValue(r.Bytes())); break;
                case 5 when wire == 0: extent = (int)r.Varint(); break;
                default: r.Skip(wire); break;
            }
        }
        var features = new List<VectorFeature>(rawFeatures.Count);
        foreach (var (start, length) in rawFeatures)
        {
            var f = ReadFeature(data.Slice(start, length), keys, values);
            if (f is not null) features.Add(f);
        }
        return new VectorLayer(name, extent <= 0 ? 4096 : extent, features);
    }

    private static object ReadValue(ReadOnlySpan<byte> data)
    {
        var r = new Pbf(data);
        object value = "";
        while (r.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 1 when wire == 2: value = Encoding.UTF8.GetString(r.Bytes()); break;
                case 2 when wire == 5: value = (double)r.Float(); break;
                case 3 when wire == 1: value = r.Double(); break;
                case 4 when wire == 0: value = (double)(long)r.Varint(); break;
                case 5 when wire == 0: value = (double)r.Varint(); break;
                case 6 when wire == 0: value = (double)ZigZag(r.Varint()); break;
                case 7 when wire == 0: value = r.Varint() != 0; break;
                default: r.Skip(wire); break;
            }
        }
        return value;
    }

    private static VectorFeature? ReadFeature(ReadOnlySpan<byte> data, List<string> keys, List<object> values)
    {
        var r = new Pbf(data);
        var kind = GeometryKind.Unknown;
        var props = new Dictionary<string, object>(StringComparer.Ordinal);
        ReadOnlySpan<byte> geometry = default;
        bool hasGeometry = false;
        while (r.Next(out var field, out var wire))
        {
            switch (field)
            {
                case 2 when wire == 2:
                    var tags = new Pbf(r.Bytes());
                    while (tags.Pair(out var key, out var value))
                        if (key < keys.Count && value < values.Count) props[keys[(int)key]] = values[(int)value];
                    break;
                case 3 when wire == 0: kind = (GeometryKind)(int)r.Varint(); break;
                case 4 when wire == 2: geometry = r.Bytes(); hasGeometry = true; break;
                default: r.Skip(wire); break;
            }
        }
        if (!hasGeometry || kind == GeometryKind.Unknown) return null;
        return new VectorFeature(kind, props, DecodeGeometry(geometry, kind));
    }

    // Read packed deltas directly. Expanding each packed byte into a uint
    // before building the final geometry created large transient arrays.
    private static List<List<(float X, float Y)>> DecodeGeometry(ReadOnlySpan<byte> data, GeometryKind kind)
    {
        var cmds = new Pbf(data);
        var parts = new List<List<(float X, float Y)>>(1);
        List<(float X, float Y)>? current = null;
        int x = 0, y = 0;
        while (cmds.Remaining > 0)
        {
            var header = (uint)cmds.Varint();
            var cmd = header & 7;
            if (cmd == 7)
            {
                if (current is { Count: > 0 } && kind == GeometryKind.Polygon) current.Add(current[0]);
                continue;
            }
            if (cmd is not (1 or 2)) break;
            int count = (int)(header >> 3);
            // At least two bytes per point. Never reserve from a count alone.
            if (cmd == 2 && current != null && count <= cmds.Remaining / 2)
                current.EnsureCapacity(current.Count + count + (kind == GeometryKind.Polygon ? 1 : 0));
            for (int k = 0; k < count; k++)
            {
                if (!cmds.Pair(out var dx, out var dy)) return parts;
                x += (int)ZigZag(dx);
                y += (int)ZigZag(dy);
                if (cmd == 1)
                {
                    current = new List<(float X, float Y)>(kind == GeometryKind.Point ? 1 : 4);
                    parts.Add(current);
                }
                current?.Add((x, y));
            }
        }
        return parts;
    }

    private static long ZigZag(ulong n) => (long)(n >> 1) ^ -(long)(n & 1);

    /// <summary>Tiny protobuf wire-format reader.</summary>
    private ref struct Pbf(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos = 0;

        public bool Next(out int field, out int wire)
        {
            field = wire = 0;
            if (_pos >= _data.Length) return false;
            var key = Varint();
            field = (int)(key >> 3);
            wire = (int)(key & 7);
            return true;
        }

        public ulong Varint()
        {
            ulong result = 0;
            var shift = 0;
            while (_pos < _data.Length)
            {
                var b = _data[_pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
                if (shift > 63) break;
            }
            return result;
        }

        public ReadOnlySpan<byte> Bytes()
        {
            var len = (int)Varint();
            len = Math.Clamp(len, 0, _data.Length - _pos);
            var s = _data.Slice(_pos, len);
            _pos += len;
            return s;
        }

        public (int Start, int Length) BytesRange()
        {
            var len = (int)Varint();
            len = Math.Clamp(len, 0, _data.Length - _pos);
            var start = _pos;
            _pos += len;
            return (start, len);
        }

        public float Float()
        {
            var v = BitConverter.ToSingle(_data.Slice(_pos, 4));
            _pos += 4;
            return v;
        }

        public double Double()
        {
            var v = BitConverter.ToDouble(_data.Slice(_pos, 8));
            _pos += 8;
            return v;
        }

        public int Remaining => _data.Length - _pos;

        public bool Pair(out uint first, out uint second)
        {
            first = second = 0;
            if (Remaining < 2) return false;
            first = (uint)Varint();
            if (Remaining == 0) return false;
            second = (uint)Varint();
            return true;
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0: Varint(); break;
                case 1: _pos += 8; break;
                case 2: _pos += (int)Varint(); break;
                case 5: _pos += 4; break;
                default: _pos = _data.Length; break;
            }
        }
    }
}
