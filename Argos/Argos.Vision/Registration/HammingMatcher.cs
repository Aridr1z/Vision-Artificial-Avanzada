using System.Numerics;
using OpenCvSharp;

namespace Argos.Vision.Registration;

/// <summary>
/// Emparejador de descriptores ORB (256 bits) con POPCNT por hardware y ratio test.
/// Sustituye a BFMatcher.KnnMatch, que gastaba casi la mitad del tiempo de cada imagen.
/// Sin estado: se puede usar desde todos los hilos a la vez.
/// </summary>
public static class HammingMatcher
{
    private const int Words = 4; // 32 bytes = 4 × 64 bits

    /// <summary>Copia los descriptores (N×32 CV_8U) a un arreglo contiguo de 64 bits.</summary>
    public static unsafe ulong[] Pack(Mat descriptors)
    {
        if (descriptors.Empty()) return Array.Empty<ulong>();
        int rows = descriptors.Rows;
        var packed = new ulong[rows * Words];
        for (int y = 0; y < rows; y++)
            new ReadOnlySpan<ulong>((void*)descriptors.Ptr(y), Words).CopyTo(packed.AsSpan(y * Words));
        return packed;
    }

    /// <summary>
    /// Índice del mejor candidato en <paramref name="train"/> para la consulta <paramref name="q"/>,
    /// o -1 si no supera el ratio test.
    /// </summary>
    public static int Match(ulong[] query, int q, ulong[] train, float ratio)
    {
        int o = q * Words;
        ulong a0 = query[o], a1 = query[o + 1], a2 = query[o + 2], a3 = query[o + 3];
        int best = int.MaxValue, second = int.MaxValue, index = -1;
        for (int i = 0; i + 3 < train.Length; i += Words)
        {
            int d = BitOperations.PopCount(a0 ^ train[i]) + BitOperations.PopCount(a1 ^ train[i + 1]);
            if (d >= second) continue;
            d += BitOperations.PopCount(a2 ^ train[i + 2]) + BitOperations.PopCount(a3 ^ train[i + 3]);
            if (d < best) { second = best; best = d; index = i / Words; }
            else if (d < second) second = d;
        }
        return second != int.MaxValue && best < ratio * second ? index : -1;
    }

    /// <summary>
    /// Orden de consulta: los puntos más fuertes primero, pero repartidos por toda la imagen
    /// (así la rotación se estima bien aunque solo se use una parte).
    /// </summary>
    public static int[] SpreadOrder(KeyPoint[] kps, Size size, int firstBatch)
    {
        const int gx = 8, gy = 6;
        int quota = Math.Max(1, firstBatch / (gx * gy) * 2);
        var used = new int[gx * gy];
        var first = new List<int>(kps.Length);
        var rest = new List<int>();
        foreach (int i in Enumerable.Range(0, kps.Length).OrderByDescending(i => kps[i].Response))
        {
            int cx = Math.Clamp((int)(kps[i].Pt.X * gx / size.Width), 0, gx - 1);
            int cy = Math.Clamp((int)(kps[i].Pt.Y * gy / size.Height), 0, gy - 1);
            if (used[cy * gx + cx]++ < quota) first.Add(i); else rest.Add(i);
        }
        first.AddRange(rest);
        return first.ToArray();
    }
}