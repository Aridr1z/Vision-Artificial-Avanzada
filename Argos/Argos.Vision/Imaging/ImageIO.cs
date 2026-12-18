using OpenCvSharp;

namespace Argos.Vision.Imaging;

/// <summary>
/// Lectura/escritura de imágenes segura con rutas Unicode (acentos, ñ):
/// Cv2.ImRead falla en Windows con esas rutas, así que se leen los bytes y se decodifican.
/// </summary>
public static class ImageIO
{
    public static readonly string[] SupportedExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };

    public static bool IsImageFile(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public static Mat Read(string path)
    {
        return Decode(File.ReadAllBytes(path), path);
    }

    /// <summary>Decodifica una imagen ya leída en memoria (el lote separa la lectura de disco del trabajo de CPU).</summary>
    public static Mat Decode(ReadOnlySpan<byte> bytes, string path)
    {
        if (bytes.IsEmpty) throw new InvalidDataException($"Archivo vacío: {path}");
        var mat = Cv2.ImDecode(bytes, ImreadModes.Color);
        if (mat.Empty())
        {
            mat.Dispose();
            throw new InvalidDataException($"No se pudo decodificar la imagen: {path}");
        }
        return mat;
    }

    public static void Write(string path, Mat image, int jpegQuality = 90)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var prms = ext is ".jpg" or ".jpeg"
            ? new[] { new ImageEncodingParam(ImwriteFlags.JpegQuality, jpegQuality) }
            : Array.Empty<ImageEncodingParam>();
        Cv2.ImEncode(ext, image, out var buf, prms);
        File.WriteAllBytes(path, buf);
    }
}
