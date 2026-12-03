using System.Numerics;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;

namespace LocalSearch.Storage;

public readonly record struct VectorHit(long Key, long ItemId, float Score);

/// <summary>
/// In-memory brute-force cosine index (vectors are L2-normalized). Images use float32; text chunks use
/// int8 with a per-vector scale to keep memory low. Thread-safe; searches run in parallel blocks.
/// </summary>
public sealed class VectorIndex
{
    private readonly ReaderWriterLockSlim _lock = new();
    private readonly bool _int8;
    private long[] _keys = new long[1024];
    private long[] _items = new long[1024];
    private float[] _f32 = [];
    private sbyte[] _i8 = [];
    private float[] _scales = [];
    private readonly Dictionary<long, int> _slotByKey = [];
    private int _count;
    private int _live;

    public VectorIndex(int dim, bool int8)
    {
        Dim = dim;
        _int8 = int8;
        Grow(1024);
    }

    public int Dim { get; }

    public int Count => _live;

    public void Upsert(long key, long itemId, ReadOnlySpan<float> v)
    {
        if (v.Length != Dim)
        {
            return;
        }

        _lock.EnterWriteLock();
        try
        {
            if (!_slotByKey.TryGetValue(key, out var slot))
            {
                if (_count == _keys.Length)
                {
                    Grow(_keys.Length * 2);
                }

                slot = _count++;
                _slotByKey[key] = slot;
                _live++;
            }

            _keys[slot] = key;
            _items[slot] = itemId;
            if (_int8)
            {
                var max = TensorPrimitives.MaxMagnitude(v);
                var scale = max > 0 ? max / 127f : 1f;
                _scales[slot] = scale;
                var dst = _i8.AsSpan(slot * Dim, Dim);
                for (var i = 0; i < Dim; i++)
                {
                    dst[i] = (sbyte)Math.Clamp((int)MathF.Round(v[i] / scale), -127, 127);
                }
            }
            else
            {
                v.CopyTo(_f32.AsSpan(slot * Dim, Dim));
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void RemoveKey(long key)
    {
        _lock.EnterWriteLock();
        try
        {
            if (_slotByKey.Remove(key, out var slot))
            {
                _items[slot] = -1;
                _live--;
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void RemoveItem(long itemId)
    {
        _lock.EnterWriteLock();
        try
        {
            for (var i = 0; i < _count; i++)
            {
                if (_items[i] == itemId)
                {
                    _slotByKey.Remove(_keys[i]);
                    _items[i] = -1;
                    _live--;
                }
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public float[]? Get(long key)
    {
        _lock.EnterReadLock();
        try
        {
            if (!_slotByKey.TryGetValue(key, out var slot))
            {
                return null;
            }

            if (!_int8)
            {
                return _f32.AsSpan(slot * Dim, Dim).ToArray();
            }

            var v = new float[Dim];
            var src = _i8.AsSpan(slot * Dim, Dim);
            for (var i = 0; i < Dim; i++)
            {
                v[i] = src[i] * _scales[slot];
            }

            return v;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    /// <summary>
    /// Returns the best <paramref name="k"/> hits with score ≥ <paramref name="minScore"/>, optionally
    /// restricted to items accepted by <paramref name="itemFilter"/>.
    /// </summary>
    public List<VectorHit> Search(ReadOnlySpan<float> query, int k, float minScore = float.MinValue, Func<long, bool>? itemFilter = null)
    {
        if (query.Length != Dim || k <= 0)
        {
            return [];
        }

        var q = query.ToArray();
        _lock.EnterReadLock();
        try
        {
            var n = _count;
            const int block = 4096;
            var blocks = (n + block - 1) / block;
            var partial = new List<VectorHit>[Math.Max(1, blocks)];
            Parallel.For(0, blocks, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, b =>
            {
                var heap = new PriorityQueue<VectorHit, float>();
                var start = b * block;
                var end = Math.Min(n, start + block);
                for (var i = start; i < end; i++)
                {
                    var item = _items[i];
                    if (item < 0 || (itemFilter is not null && !itemFilter(item)))
                    {
                        continue;
                    }

                    var s = _int8 ? DotI8(q, _i8.AsSpan(i * Dim, Dim)) * _scales[i] : TensorPrimitives.Dot(q, _f32.AsSpan(i * Dim, Dim));
                    if (s < minScore)
                    {
                        continue;
                    }

                    if (heap.Count < k)
                    {
                        heap.Enqueue(new VectorHit(_keys[i], item, s), s);
                    }
                    else if (heap.TryPeek(out _, out var worst) && s > worst)
                    {
                        heap.DequeueEnqueue(new VectorHit(_keys[i], item, s), s);
                    }
                }

                var list = new List<VectorHit>(heap.Count);
                while (heap.TryDequeue(out var h, out _))
                {
                    list.Add(h);
                }

                partial[b] = list;
            });

            return partial.Where(p => p is not null).SelectMany(p => p).OrderByDescending(h => h.Score).Take(k).ToList();
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    private static float DotI8(float[] q, ReadOnlySpan<sbyte> b)
    {
        var sum = 0f;
        var i = 0;
        if (Vector.IsHardwareAccelerated && b.Length >= Vector<float>.Count)
        {
            var acc = Vector<float>.Zero;
            Span<float> tmp = stackalloc float[Vector<float>.Count];
            for (; i <= b.Length - Vector<float>.Count; i += Vector<float>.Count)
            {
                for (var j = 0; j < tmp.Length; j++)
                {
                    tmp[j] = b[i + j];
                }

                acc += new Vector<float>(q, i) * new Vector<float>(tmp);
            }

            sum = Vector.Sum(acc);
        }

        for (; i < b.Length; i++)
        {
            sum += q[i] * b[i];
        }

        return sum;
    }

    private void Grow(int capacity)
    {
        Array.Resize(ref _keys, capacity);
        Array.Resize(ref _items, capacity);
        if (_int8)
        {
            Array.Resize(ref _i8, capacity * Dim);
            Array.Resize(ref _scales, capacity);
        }
        else
        {
            Array.Resize(ref _f32, capacity * Dim);
        }
    }

    /// <summary>Loads all vectors of a model from a vec_* table.</summary>
    public static VectorIndex Load(Database db, string table, string keyColumn, string itemColumn, string model, int dim, bool int8)
    {
        ArgumentNullException.ThrowIfNull(db);
        var index = new VectorIndex(dim, int8);
        db.Read(c =>
        {
            using var cmd = c.Cmd($"SELECT {keyColumn}, {itemColumn}, vec FROM {table} WHERE model=@m").P("@m", model);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var blob = (byte[])r.GetValue(2);
                index.Upsert(r.GetInt64(0), r.GetInt64(1), VectorCodec.Decode(blob));
            }

            return 0;
        });
        return index;
    }

    internal static ReadOnlySpan<float> AsFloats(byte[] blob) => MemoryMarshal.Cast<byte, float>(blob.AsSpan(1));
}
