using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace OmniToolbox.Game.Crafting.SirenCraft;

public readonly record struct CraftEstimate(float Value, float Seconds)
{
    public static CraftEstimate operator +(CraftEstimate a, CraftEstimate b) => new(a.Value + b.Value, a.Seconds + b.Seconds);
    public static CraftEstimate operator *(float p, CraftEstimate a) => new(p * a.Value, p * a.Seconds);
}

public sealed class CraftValueNet
{
    public const int   WIDE      = 256;
    public const int   NARROW    = 32;
    public const float TIME_UNIT = 75f;
    public const float TIME_STEP = 2.5f;

    private const uint MAGIC = 0x35564353;

    private static readonly int Bias1   = CraftEncoder.Size * WIDE;
    private static readonly int Weight2 = Bias1 + WIDE;
    private static readonly int Bias2   = Weight2 + (NARROW * WIDE);
    private static readonly int Weight3 = Bias2 + NARROW;
    private static readonly int Bias3   = Weight3 + (NARROW * NARROW);
    private static readonly int Weight4 = Bias3 + NARROW;
    private static readonly int Bias4   = Weight4 + NARROW;
    private static readonly int Weight5 = Bias4 + 1;
    private static readonly int Bias5   = Weight5 + NARROW;
    private static readonly int Count   = Bias5 + 1;

    [ThreadStatic]
    private static float[]? scratch;

    private readonly float[] parameters = new float[Count];

    public float TimeFactor { get; private set; } = 0.9997f;
    public float GambleCost { get; private set; }

    public float[] Prepare(CraftSpec spec)
    {
        Span<int> index = stackalloc int[CraftEncoder.MAX_ACTIVE];
        Span<float> weight = stackalloc float[CraftEncoder.MAX_ACTIVE];
        var n = CraftEncoder.EncodeCraft(spec, index, weight);
        var start = parameters.AsSpan(Bias1, WIDE).ToArray();
        for (var k = 0; k < n; k++)
            AddScaled(start, parameters.AsSpan(index[k] * WIDE, WIDE), weight[k]);
        return start;
    }

    public CraftEstimate Evaluate(ReadOnlySpan<float> start, ReadOnlySpan<int> index, ReadOnlySpan<float> weight)
    {
        var buffer = (scratch ??= new float[WIDE + (2 * NARROW)]).AsSpan();
        var h1 = buffer[..WIDE];
        var h2 = buffer.Slice(WIDE, NARROW);
        var h3 = buffer.Slice(WIDE + NARROW, NARROW);
        var z = Forward(start, index, weight, h1, h2, h3);
        var seconds = parameters[Bias5] + Dot(h3, parameters.AsSpan(Weight5, NARROW));
        return new(1f / (1f + MathF.Exp(-z)), Math.Max(1f, seconds * TIME_UNIT));
    }

    private float Forward
    (
        ReadOnlySpan<float> start,
        ReadOnlySpan<int>   index,
        ReadOnlySpan<float> weight,
        Span<float>         h1,
        Span<float>         h2,
        Span<float>         h3
    )
    {
        ReadOnlySpan<float> p = parameters;
        start.CopyTo(h1);
        for (var k = 0; k < index.Length; k++)
            AddScaled(h1, p.Slice(index[k] * WIDE, WIDE), weight[k]);
        Relu(h1);
        for (var j = 0; j < NARROW; j++)
            h2[j] = MathF.Max(0f, p[Bias2 + j] + Dot(h1, p.Slice(Weight2 + (j * WIDE), WIDE)));
        for (var j = 0; j < NARROW; j++)
            h3[j] = MathF.Max(0f, p[Bias3 + j] + Dot(h2, p.Slice(Weight3 + (j * NARROW), NARROW)));
        return p[Bias4] + Dot(h3, p.Slice(Weight4, NARROW));
    }

    private static void AddScaled(Span<float> to, ReadOnlySpan<float> from, float factor)
    {
        var t = MemoryMarshal.Cast<float, Vector256<float>>(to);
        var f = MemoryMarshal.Cast<float, Vector256<float>>(from);
        var scale = Vector256.Create(factor);
        for (var i = 0; i < t.Length && i < f.Length; i++)
            t[i] = Vector256.MultiplyAddEstimate(f[i], scale, t[i]);
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var x = MemoryMarshal.Cast<float, Vector256<float>>(a);
        var y = MemoryMarshal.Cast<float, Vector256<float>>(b);
        Vector256<float> s0 = default, s1 = default, s2 = default, s3 = default;
        for (var i = 0; i + 3 < x.Length && i + 3 < y.Length; i += 4)
        {
            s0 = Vector256.MultiplyAddEstimate(x[i], y[i], s0);
            s1 = Vector256.MultiplyAddEstimate(x[i + 1], y[i + 1], s1);
            s2 = Vector256.MultiplyAddEstimate(x[i + 2], y[i + 2], s2);
            s3 = Vector256.MultiplyAddEstimate(x[i + 3], y[i + 3], s3);
        }

        return Vector256.Sum(s0 + s1 + (s2 + s3));
    }

    private static void Relu(Span<float> values)
    {
        var x = MemoryMarshal.Cast<float, Vector256<float>>(values);
        for (var i = 0; i < x.Length; i++)
            x[i] = Vector256.Max(x[i], Vector256<float>.Zero);
    }

    public static CraftValueNet Load(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        var magic = reader.ReadUInt32();
        if (magic != MAGIC || reader.ReadInt32() != WIDE || reader.ReadInt32() != NARROW)
            throw new InvalidDataException("Embedded SirenCraft network header mismatch.");

        var net = new CraftValueNet
        {
            TimeFactor = reader.ReadSingle(),
            GambleCost = reader.ReadSingle()
        };

        var blockCount = reader.ReadInt32();
        var stored = new (string Name, int Size)[blockCount];
        for (var i = 0; i < blockCount; i++)
            stored[i] = (reader.ReadString(), reader.ReadInt32());

        foreach (var (name, size) in stored)
        {
            var rows = new float[size * WIDE];
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(rows.AsSpan()));
            for (var i = 0; i < CraftEncoder.Layout.Length; i++)
            {
                var block = CraftEncoder.Layout[i];
                if (!string.Equals(block.Name, name, StringComparison.Ordinal))
                    continue;
                rows.AsSpan(0, Math.Min(size, block.Size) * WIDE).CopyTo(net.parameters.AsSpan(block.Offset * WIDE));
                break;
            }
        }

        var tail = MemoryMarshal.AsBytes(net.parameters.AsSpan(Bias1));
        if (reader.BaseStream.ReadAtLeast(tail, tail.Length, throwOnEndOfStream: false) < (Weight5 - Bias1) * sizeof(float))
            throw new InvalidDataException("Embedded SirenCraft network payload truncated.");

        return net;
    }
}
