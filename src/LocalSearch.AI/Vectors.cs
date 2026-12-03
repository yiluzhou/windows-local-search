using System.Numerics.Tensors;

namespace LocalSearch.AI;

public static class Vectors
{
    public static void NormalizeInPlace(Span<float> v)
    {
        var norm = TensorPrimitives.Norm(v);
        if (norm > 1e-12f)
        {
            TensorPrimitives.Divide(v, norm, v);
        }
    }

    public static float Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => TensorPrimitives.Dot(a, b);
}
