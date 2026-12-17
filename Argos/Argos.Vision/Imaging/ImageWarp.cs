using OpenCvSharp;

namespace Argos.Vision.Imaging;

public static class ImageWarp
{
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
