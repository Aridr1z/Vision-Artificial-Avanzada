using OpenCvSharp;

namespace Argos.Vision.Imaging;

public static class ImageWarp
{
    /// <summary>
    /// Reduce la imagen para alinear y analizar la luz. Va a mitades (promedio 2×2, muy rápido con SIMD) y termina con
    /// una interpolación lineal de menos de 2×: casi igual de limpio que INTER_AREA y varias veces más rápido.
    /// La golden y las imágenes deben usar siempre este mismo método.
    /// </summary>
    public static Mat Reduce(Mat src, double scale)
    {
        var size = new Size(Math.Max(1, (int)Math.Round(src.Width * scale)), Math.Max(1, (int)Math.Round(src.Height * scale)));
        Mat current = src;
        while (current.Width / 2 >= size.Width && current.Height / 2 >= size.Height && current.Width / 2 > 1)
        {
            var half = new Mat();
            // Tamaño par: así es siempre el promedio exacto 2×2.
            using (var even = new Mat(current, new Rect(0, 0, current.Width & ~1, current.Height & ~1)))
                Cv2.Resize(even, half, new Size(even.Width / 2, even.Height / 2), 0, 0, InterpolationFlags.Area);
            if (!ReferenceEquals(current, src)) current.Dispose();
            current = half;
        }
        if (current.Size() == size) return ReferenceEquals(current, src) ? src.Clone() : current;
        var dst = new Mat();
        Cv2.Resize(current, dst, size, 0, 0, InterpolationFlags.Linear);
        if (!ReferenceEquals(current, src)) current.Dispose();
        return dst;
    }

    /// <summary>
    /// Recorta <paramref name="dst"/> (rectángulo en coordenadas golden) de la imagen fuente,
    /// aplicando la transformación fuente→golden. Solo se interpola el recorte, no la imagen
    /// completa: es la clave para que el lote de miles de imágenes sea rápido en CPU.
    /// </summary>
    public static Mat WarpCrop(Mat src, Affine2D srcToGolden, Rect dst,
        InterpolationFlags interp = InterpolationFlags.Linear)
    {
        var local = Affine2D.Translation(-dst.X, -dst.Y).After(srcToGolden);
        using var m = local.ToMat();
        var outMat = new Mat();
        Cv2.WarpAffine(src, outMat, m, new Size(dst.Width, dst.Height), interp, BorderTypes.Replicate);
        return outMat;
    }
}
