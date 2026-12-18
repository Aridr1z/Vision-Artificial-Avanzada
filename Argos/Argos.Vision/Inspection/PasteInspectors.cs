using Argos.Vision.Imaging;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Inspection;

/// <summary>Lo que se aprende de la pasta en la golden.</summary>
public sealed class PasteModel : IDisposable, ITeachDiagnostics
{
    public required PasteSegmentation Segmentation { get; init; }
    public int Threshold => Segmentation.Threshold;
    public required Mat PasteMask { get; init; }
    public int Area { get; init; }
    public Point2d Centroid { get; init; }
    /// <summary>Eje (esqueleto) de la línea golden; solo en líneas.</summary>
    public Mat? Skeleton { get; init; }
    public int SkeletonLength { get; init; }
    public int Segments { get; init; }
    public string? Warning { get; init; }
    public void Dispose() { PasteMask.Dispose(); Skeleton?.Dispose(); }
}

internal static class PasteTeach
{

    public static Point2d Centroid(Mat bin)
    {
        var m = Cv2.Moments(bin, true);
        return m.M00 > 0 ? new Point2d(m.M10 / m.M00, m.M01 / m.M00) : new Point2d(bin.Cols / 2.0, bin.Rows / 2.0);
    }

    /// <summary>Cuenta tramos conectados de <paramref name="bin"/> que recorren el eje (≥ minOverlap px).</summary>
    public static int CountSegmentsOnPath(Mat bin, Mat skeleton, int minOverlap)
    {
        using var labels = new Mat();
        int n = Cv2.ConnectedComponents(bin, labels, PixelConnectivity.Connectivity8);
        if (n <= 1) return 0;
        var counts = new int[n];
        int rows = skeleton.Rows;
        for (int y = 0; y < rows; y++)
        {
            var sk = Morphology.Row(skeleton, y);
            var lab = Morphology.RowInt(labels, y);
            for (int x = 0; x < sk.Length; x++)
                if (sk[x] != 0) counts[lab[x]]++;
        }
        int segs = 0;
        for (int i = 1; i < n; i++) if (counts[i] >= minOverlap) segs++;
        return segs;
    }
}

/// <summary>
/// Línea de pasta: se esqueletiza la pasta golden (recorrido esperado, sirve para líneas rectas,
/// curvas, en L, zigzag...) y se comprueba que la pasta de la imagen cubra ese recorrido.
/// Criterios: cobertura, hueco máximo, continuidad (nº de tramos), ancho y reflejos.
/// </summary>
public sealed class PasteLineInspector : RoiInspectorBase<PasteLineParams, PasteModel>
{
    public override RoiType Type => RoiType.PasteLine;
    public override int GetMargin(Roi roi) => 2 + ((roi.Params as PasteLineParams)?.TolerancePx ?? 2);

    protected override PasteModel TeachCore(RoiTeachContext ctx, PasteLineParams p)
    {
        // Lo que se descarta por fino debe ser más fino que la línea más delgada que aún se acepta.
        var seg = PasteSegmentation.Teach(p.Segmentation, ctx.Crop, ctx.Mask, ctx.CropRect, Math.Clamp(0.8 * p.MinWidthRatio, 0.2, 0.45));
        var mask = seg.Segment(ctx.Crop, ctx.Mask, null);
        // Cierre previo para que el esqueleto no tenga agujeros/ramas espurias.
        using var closed = new Mat();
        using (var k = Morphology.Ellipse(5)) Cv2.MorphologyEx(mask, closed, MorphTypes.Close, k);
        var skel = Morphology.Thin(closed);
        Morphology.PruneSpurs(skel, Math.Max(8, 1.5 * seg.PasteWidth));
        int len = Cv2.CountNonZero(skel);
        int area = Cv2.CountNonZero(mask);
        string? warn = null;
        if (area == 0 || len < 5) warn = "no se detecta pasta: márcala con el pincel «Esto es pasta»";
        double coverage = ctx.Mask.Empty() ? 0 : area / (double)Math.Max(1, Cv2.CountNonZero(ctx.Mask));
        if (warn is null && coverage > 0.9) warn = $"la pasta ocupa {coverage:P0} de la ROI: deja fondo alrededor o márcala con los pinceles";
        return new PasteModel
        {
            Segmentation = seg, PasteMask = mask, Area = area, Centroid = PasteTeach.Centroid(mask),
            Skeleton = skel, SkeletonLength = len,
            Segments = len > 0 ? Math.Max(1, PasteTeach.CountSegmentsOnPath(mask, skel, 5)) : 0,
            Warning = warn
        };
    }

    protected override void InspectCore(RoiInspectContext ctx, PasteLineParams p, PasteModel g, RoiResult r)
    {
        if (g.Skeleton is null || g.SkeletonLength < 5)
        {
            r.Pass = false; r.Message = "Golden sin pasta detectada"; return;
        }
        using var paste = g.Segmentation.Segment(ctx.Crop, ctx.Mask, ctx.GlareMask);

        // 1) Cobertura del recorrido golden con tolerancia.
        using var dil = new Mat();
        using (var k = Morphology.Ellipse(2 * p.TolerancePx + 1)) Cv2.Dilate(paste, dil, k);
        using var glareDil = new Mat();
        Cv2.Dilate(ctx.GlareMask, glareDil, null, iterations: 1);

        using var covered = new Mat();
        Cv2.BitwiseAnd(g.Skeleton, dil, covered);
        using var notDil = new Mat();
        Cv2.BitwiseNot(dil, notDil);
        using var missing = new Mat();
        Cv2.BitwiseAnd(g.Skeleton, notDil, missing);
        using var unknown = new Mat();
        Cv2.BitwiseAnd(missing, glareDil, unknown);
        using var notGlare = new Mat();
        Cv2.BitwiseNot(glareDil, notGlare);
        using var uncovered = new Mat();
        Cv2.BitwiseAnd(missing, notGlare, uncovered);

        int len = g.SkeletonLength;
        int nCovered = Cv2.CountNonZero(covered);
        int nUnknown = Cv2.CountNonZero(unknown);
        int known = Math.Max(1, len - nUnknown);
        double coverage = nCovered / (double)known;
        double unknownFrac = nUnknown / (double)len;

        // 2) Huecos: tramos conectados del recorrido sin pasta.
        int maxGap = 0;
        using (var labels = new Mat())
        using (var stats = new Mat())
        using (var cents = new Mat())
        {
            int n = Cv2.ConnectedComponentsWithStats(uncovered, labels, stats, cents, PixelConnectivity.Connectivity8);
            for (int i = 1; i < n; i++)
            {
                int a = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
                maxGap = Math.Max(maxGap, a);
                if (a > p.MaxGapPx)
                    r.DefectPoints.Add(ctx.ToGolden(cents.At<double>(i, 0), cents.At<double>(i, 1)));
            }
        }

        // 3) Continuidad: nº de tramos de pasta sobre el recorrido. Las zonas con reflejo se tratan
        //    como "desconocidas" (cuentan en Reflejo), no como corte, para no partir la línea artificialmente.
        int segments;
        using (var conn = new Mat())
        {
            Cv2.BitwiseOr(paste, glareDil, conn);
            segments = PasteTeach.CountSegmentsOnPath(conn, g.Skeleton, 5);
        }

        // 4) Ancho medio relativo (área de pasta cerca del recorrido / longitud).
        using var nearPath = new Mat();
        using (var k = Morphology.Ellipse(9))
        using (var goldDil = new Mat())
        {
            Cv2.Dilate(g.PasteMask, goldDil, k);
            Cv2.BitwiseAnd(paste, goldDil, nearPath);
        }
        double widthRatio = g.Area > 0 ? Cv2.CountNonZero(nearPath) / (double)g.Area : 0;

        r.Metrics["Cobertura"] = Math.Round(coverage, 4);
        r.Metrics["HuecoMax_px"] = maxGap;
        r.Metrics["Tramos"] = segments;
        r.Metrics["TramosGolden"] = g.Segments;
        r.Metrics["AnchoRel"] = Math.Round(widthRatio, 3);
        r.Metrics["Reflejo"] = Math.Round(unknownFrac, 3);
        r.Metrics["Umbral"] = g.Threshold;

        var fails = new List<string>();
        if (unknownFrac > p.MaxUnknownFraction) fails.Add($"reflejo tapa {unknownFrac:P0}");
        if (coverage < p.MinCoverage) fails.Add($"cobertura {coverage:P1}");
        if (maxGap > p.MaxGapPx) fails.Add($"hueco {maxGap}px");
        if (p.RequireContinuity && segments > g.Segments) fails.Add($"discontinua ({segments} tramos)");
        if (segments == 0) fails.Add("sin pasta");
        if (widthRatio < p.MinWidthRatio) fails.Add($"ancho {widthRatio:P0}");

        r.Pass = fails.Count == 0;
        r.Message = r.Pass ? $"OK cobertura {coverage:P1}" : string.Join(", ", fails);
    }
}

/// <summary>Punto de pasta: el área de pasta en la zona debe ser suficiente (y no excesiva).</summary>
public sealed class PasteDotInspector : RoiInspectorBase<PasteDotParams, PasteModel>
{
    public override RoiType Type => RoiType.PasteDot;

    protected override PasteModel TeachCore(RoiTeachContext ctx, PasteDotParams p)
    {
        var seg = PasteSegmentation.Teach(p.Segmentation, ctx.Crop, ctx.Mask, ctx.CropRect, 0.3);
        var mask = seg.Segment(ctx.Crop, ctx.Mask, null);
        int area = Cv2.CountNonZero(mask);
        return new PasteModel
        {
            Segmentation = seg, PasteMask = mask, Area = area, Centroid = PasteTeach.Centroid(mask),
            Warning = area == 0 ? "no se detecta pasta: márcala con el pincel «Esto es pasta»" : null
        };
    }

    protected override void InspectCore(RoiInspectContext ctx, PasteDotParams p, PasteModel g, RoiResult r)
    {
        using var paste = g.Segmentation.Segment(ctx.Crop, ctx.Mask, ctx.GlareMask);
        int area = Cv2.CountNonZero(paste);
        int roiArea = Math.Max(1, ctx.Golden.MaskArea);
        // Solo estorba el reflejo que cae donde debe haber pasta; el del metal de alrededor no oculta nada.
        using var glareOnPaste = new Mat();
        Cv2.BitwiseAnd(ctx.GlareMask, g.PasteMask, glareOnPaste);
        int hidden = Cv2.CountNonZero(glareOnPaste);
        double glare = g.Area > 0 ? hidden / (double)g.Area : 0;
        double ratio = g.Area > 0 ? area / (double)Math.Max(1, g.Area - hidden) : 0;
        double fill = 100.0 * area / roiArea;
        var c = PasteTeach.Centroid(paste);
        double offset = area > 0 ? Math.Sqrt(Math.Pow(c.X - g.Centroid.X, 2) + Math.Pow(c.Y - g.Centroid.Y, 2)) : double.NaN;

        r.Metrics["Area_px"] = area;
        r.Metrics["AreaGolden_px"] = g.Area;
        r.Metrics["AreaRel"] = Math.Round(ratio, 3);
        r.Metrics["Relleno_%"] = Math.Round(fill, 2);
        if (!double.IsNaN(offset)) r.Metrics["Desplaz_px"] = Math.Round(offset, 2);
        r.Metrics["Reflejo"] = Math.Round(glare, 3);
        r.Metrics["Umbral"] = g.Threshold;

        var fails = new List<string>();
        if (glare > p.MaxUnknownFraction) fails.Add($"reflejo tapa {glare:P0}");
        if (ratio < p.MinAreaRatio) fails.Add($"pasta insuficiente ({ratio:P0} de golden)");
        if (p.MaxAreaRatio > 0 && ratio > p.MaxAreaRatio) fails.Add($"exceso de pasta ({ratio:P0})");
        if (p.MinFillPercent > 0 && fill < p.MinFillPercent) fails.Add($"relleno {fill:0.#}%");
        if (p.MaxCentroidOffsetPx > 0 && area > 0 && offset > p.MaxCentroidOffsetPx) fails.Add($"desplazada {offset:0.#}px");

        r.Pass = fails.Count == 0;
        r.Message = r.Pass ? $"OK área {ratio:P0}" : string.Join(", ", fails);
        if (!r.Pass) r.DefectPoints.Add(ctx.ToGolden(g.Centroid.X, g.Centroid.Y));
    }
}
