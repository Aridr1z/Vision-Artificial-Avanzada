using OpenCvSharp;

namespace Argos.Vision.Registration;

/// <summary>Puntos ORB de una imagen con sus descriptores listos para <see cref="HammingMatcher"/>. Inmutable.</summary>
public sealed class OrbFeatures
{
    /// <summary>
    /// Búsqueda rápida: pocos niveles, porque la cámara está fija y la placa casi no cambia de tamaño.
    /// Los niveles altos (imagen muy reducida) además ubican peor los puntos, así que también es más precisa.
    /// </summary>
    public const int FastCount = 1500, FastLevels = 3;
    /// <summary>Búsqueda completa, para las imágenes en que la rápida no da una alineación segura.</summary>
    public const int FullLevels = 8;

    public KeyPoint[] KeyPoints { get; }
    public ulong[] Descriptors { get; }

    private OrbFeatures(KeyPoint[] keyPoints, ulong[] descriptors) { KeyPoints = keyPoints; Descriptors = descriptors; }

    public static OrbFeatures Detect(Mat gray, Mat? mask, int count, int levels)
    {
        using var orb = ORB.Create(count, 1.2f, levels);
        using var desc = new Mat();
        orb.DetectAndCompute(gray, mask, out var kps, desc);
        return new OrbFeatures(kps, HammingMatcher.Pack(desc));
    }
}
