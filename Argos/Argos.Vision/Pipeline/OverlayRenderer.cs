using Argos.Vision.Inspection;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Pipeline;

/// <summary>Dibuja ROIs, defectos y veredicto sobre una imagen en el marco de la golden.</summary>
public static class OverlayRenderer
{
    public static readonly Scalar PassColor = new(60, 200, 60);
    public static readonly Scalar FailColor = new(40, 40, 230);
    public static readonly Scalar InfoColor = new(230, 180, 40);

    public static void Draw(Mat img, double scale, GoldenModel golden, InspectionResult result)
    {
        int thick = Math.Max(1, (int)Math.Round(img.Width / 700.0));
        double font = Math.Max(0.4, img.Width / 1800.0);
        var byName = result.Rois.ToDictionary(r => r.RoiName, r => r, StringComparer.Ordinal);

        foreach (var roi in golden.Recipe.Rois.Where(r => r.Enabled))
        {
            if (!RoiGeometry.IsValid(roi.Shape, roi.Points)) continue;
            Scalar color = InfoColor;
            if (roi.Type != RoiType.RegistrationArea)
                color = byName.TryGetValue(roi.Name, out var rr) ? (rr.Pass ? PassColor : FailColor) : FailColor;
            else if (!result.Registration.Success) color = FailColor;
            RoiGeometry.Draw(img, roi.Shape, roi.Points, 0, 0, scale, color, roi.Type == RoiType.RegistrationArea ? 1 : thick);
            if (roi.Type == RoiType.RegistrationArea) continue;
            var b = RoiGeometry.BoundsF(roi.Shape, roi.Points);
            var org = new Point(b.X * scale, Math.Max(12, b.Y * scale - 4));
            Cv2.PutText(img, roi.Name, org, HersheyFonts.HersheySimplex, font, color, thick, LineTypes.AntiAlias);
        }

        foreach (var rr in result.Rois)
            foreach (var p in rr.DefectPoints)
                Cv2.Circle(img, new Point(p.X * scale, p.Y * scale), Math.Max(6, (int)(12 * font)), FailColor, thick + 1,
                    LineTypes.AntiAlias);

        string verdict = result.Status switch
        {
            InspectionStatus.Pass => "PASS",
            InspectionStatus.Fail => "FAIL",
            _ => "ERROR"
        };
        var vColor = result.Status == InspectionStatus.Pass ? PassColor : FailColor;
        Cv2.PutText(img, verdict, new Point(10, 40 * font + 10), HersheyFonts.HersheyDuplex, font * 1.6, vColor,
            thick + 1, LineTypes.AntiAlias);
        var reg = result.Registration;
        string info = reg.Success
            ? $"{reg.Method}  dx={reg.Dx:0.0} dy={reg.Dy:0.0} ang={reg.AngleDeg:0.00}"
            : "Registro fallido";
        Cv2.PutText(img, info, new Point(10, 75 * font + 14), HersheyFonts.HersheySimplex, font * 0.8, InfoColor,
            Math.Max(1, thick - 1), LineTypes.AntiAlias);
    }

    /// <summary>Vista de enseñanza: tiñe la pasta detectada en la golden para validar la segmentación.</summary>
    public static Mat DrawTeach(GoldenModel golden)
    {
        var img = golden.Image.Clone();
        foreach (var groi in golden.Rois)
        {
            if (groi.Model is not PasteModel pm) continue;
            var local = ClipTo(groi.CropRect, img);
            if (local.Width <= 0 || local.Height <= 0) continue;
            using var region = new Mat(img, local);
            var offset = new Rect(local.X - groi.CropRect.X, local.Y - groi.CropRect.Y, local.Width, local.Height);
            using var mask = new Mat(pm.PasteMask, offset);
            using var tint = new Mat(region.Size(), region.Type(), new Scalar(255, 0, 255));
            using var blended = new Mat();
            Cv2.AddWeighted(region, 0.45, tint, 0.55, 0, blended);
            blended.CopyTo(region, mask);
            if (pm.Skeleton is not null)
            {
                using var sk = new Mat(pm.Skeleton, offset);
                region.SetTo(new Scalar(0, 255, 255), sk);
            }
        }
        return img;
    }

    private static Rect ClipTo(Rect r, Mat img) => r.Intersect(new Rect(0, 0, img.Width, img.Height));
}
