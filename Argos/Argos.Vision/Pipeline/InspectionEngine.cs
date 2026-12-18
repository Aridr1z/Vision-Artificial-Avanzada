using System.Diagnostics;
using Argos.Vision.Imaging;
using Argos.Vision.Inspection;
using Argos.Vision.Models;
using Argos.Vision.Registration;
using OpenCvSharp;

namespace Argos.Vision.Pipeline;

public enum OverlayMode
{
    None,
    /// <summary>Overlay reducido solo si la placa falla (para guardar NG en lote).</summary>
    SmallOnFail,
    /// <summary>Overlay reducido siempre.</summary>
    Small,
    /// <summary>Overlay a resolución completa (vista de una sola imagen).</summary>
    Full
}

public sealed class InspectionOutput : IDisposable
{
    public required InspectionResult Result { get; init; }
    /// <summary>Imagen alineada a la golden con las ROIs dibujadas (o null).</summary>
    public Mat? Overlay { get; set; }
    /// <summary>Escala del overlay respecto a la resolución completa.</summary>
    public double OverlayScale { get; set; } = 1;
    /// <summary>Imagen alineada sin marcas, a resolución completa (solo con OverlayMode.Full).</summary>
    public Mat? Aligned { get; set; }
    public void Dispose() { Overlay?.Dispose(); Aligned?.Dispose(); }
}

/// <summary>
/// Motor de inspección de una imagen:
///   1) reducir → 2) registrar (IR) → 3) analizar histograma y decidir correcciones →
///   4) por cada ROI: recortar alineado, enmascarar reflejos, normalizar, inspeccionar → 5) PASS/FAIL.
/// Es thread-safe: solo lee el <see cref="GoldenModel"/> y no guarda estado entre llamadas.
/// </summary>
public sealed class InspectionEngine
{
    private readonly RegistrationChain _registration;
    public GoldenModel Golden { get; }

    public InspectionEngine(GoldenModel golden)
    {
        Golden = golden;
        _registration = RegistrationChain.Create(golden.Recipe.Registration);
    }

    public InspectionOutput Inspect(Mat testBgr, string filePath, OverlayMode overlay = OverlayMode.None)
    {
        var sw = Stopwatch.StartNew();
        var result = new InspectionResult { FilePath = filePath };
        var output = new InspectionOutput { Result = result };
        var g = Golden;
        try
        {
            double s = g.SmallScale;
            using var small = new Mat();
            Cv2.Resize(testBgr, small, new Size(), s, s, InterpolationFlags.Area);
            using var smallGray = new Mat();
            Cv2.CvtColor(small, smallGray, ColorConversionCodes.BGR2GRAY);
            using var reg = GoldenModel.PrepareForRegistration(smallGray);

            // --- Registro de imagen ---
            var (mSmall, regInfo) = _registration.Register(g, reg);
            var (dx, dy) = RegistrationChain.Displacement(mSmall, g.SmallGray.Size(), s);
            regInfo.Dx = dx; regInfo.Dy = dy;
            regInfo.AngleDeg = mSmall.AngleDeg; regInfo.Scale = mSmall.Scale;
            result.Registration = regInfo;

            // imagen completa → golden completa:  S(1/s) ∘ mSmall ∘ S(s)
            var mFull = Affine2D.Scaling(1 / s).After(mSmall).After(Affine2D.Scaling(s));

            using var alignedSmall = new Mat();
            using (var m = mSmall.ToMat())
                Cv2.WarpAffine(small, alignedSmall, m, g.SmallBgr.Size(), InterpolationFlags.Linear, BorderTypes.Constant);

            if (!regInfo.Success)
            {
                result.Status = InspectionStatus.Fail;
                RenderOverlay(output, overlay, testBgr, alignedSmall, mFull);
                return output;
            }

            // --- Análisis de histograma y correcciones ---
            using var valid = new Mat();
            using (var ones = new Mat(small.Size(), MatType.CV_8UC1, Scalar.All(255)))
            using (var m = mSmall.ToMat())
                Cv2.WarpAffine(ones, valid, m, g.SmallBgr.Size(), InterpolationFlags.Nearest, BorderTypes.Constant);
            using var correction = PhotometricNormalizer.Analyze(g, alignedSmall, valid);
            result.Photometric = correction.Report;

            // --- Inspección por ROI (solo dentro de cada ROI) ---
            var pre = g.Recipe.Preprocess;
            foreach (var groi in g.Rois)
            {
                using var crop = ImageWarp.WarpCrop(testBgr, mFull, groi.CropRect);
                using var glare = GlareMask(crop, groi, pre);
                using var normalized = correction.Apply(crop, groi.CropRect);
                var ctx = new RoiInspectContext { Golden = groi, Crop = normalized, GlareMask = glare };
                result.Rois.Add(groi.Inspector.Inspect(ctx));
            }
            result.Status = result.Rois.All(r => r.Pass) ? InspectionStatus.Pass : InspectionStatus.Fail;
            RenderOverlay(output, overlay, testBgr, alignedSmall, mFull);
        }
        catch (Exception ex)
        {
            result.Status = InspectionStatus.Error;
            result.Error = ex.Message;
        }
        finally
        {
            result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        }
        return output;
    }

    /// <summary>Saturado en la imagen pero no en la golden ⇒ reflejo especular.</summary>
    private static Mat GlareMask(Mat crop, GoldenRoi groi, PreprocessSettings pre)
    {
        using var gray = new Mat();
        Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
        var glare = new Mat();
        Cv2.Threshold(gray, glare, pre.GlareThreshold - 1, 255, ThresholdTypes.Binary);
        using (var goldDark = new Mat())
        {
            Cv2.Threshold(groi.Gray, goldDark, pre.GlareThreshold - pre.GlareMargin, 255, ThresholdTypes.BinaryInv);
            Cv2.BitwiseAnd(glare, goldDark, glare);
        }
        if (Cv2.CountNonZero(glare) > 0)
            Cv2.Dilate(glare, glare, null, iterations: 2);
        Cv2.BitwiseAnd(glare, groi.Mask, glare);
        return glare;
    }

    private void RenderOverlay(InspectionOutput output, OverlayMode mode, Mat testBgr, Mat alignedSmall, Affine2D mFull)
    {
        bool fail = output.Result.Status != InspectionStatus.Pass;
        switch (mode)
        {
            case OverlayMode.None:
            case OverlayMode.SmallOnFail when !fail:
                return;
            case OverlayMode.Full:
                {
                    var full = new Mat();
                    using (var m = mFull.ToMat())
                        Cv2.WarpAffine(testBgr, full, m, Golden.Size, InterpolationFlags.Linear, BorderTypes.Constant);
                    output.Aligned = full.Clone();
                    OverlayRenderer.Draw(full, 1.0, Golden, output.Result);
                    output.Overlay = full;
                    output.OverlayScale = 1.0;
                    return;
                }
            default:
                {
                    var img = alignedSmall.Clone();
                    OverlayRenderer.Draw(img, Golden.SmallScale, Golden, output.Result);
                    output.Overlay = img;
                    output.OverlayScale = Golden.SmallScale;
                    return;
                }
        }
    }
}
