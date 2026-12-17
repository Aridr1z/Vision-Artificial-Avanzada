using Argos.Vision.Imaging;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Inspection;

/// <summary>Patrón de un componente en una o dos representaciones (bordes / intensidad).</summary>
public sealed class ComponentTemplate : IDisposable
{
    public Mat? Edges { get; init; }
    public Mat? Intensity { get; init; }

    public static ComponentTemplate From(Mat gray, MatchMode mode) => new()
    {
        Edges = mode != MatchMode.Intensity ? ScrewInspector.Feature(gray, true) : null,
        Intensity = mode != MatchMode.Edges ? ScrewInspector.Feature(gray, false) : null
    };

    public ComponentTemplate Rotate180()
    {
        Mat? R(Mat? m) { if (m is null) return null; var r = new Mat(); Cv2.Rotate(m, r, RotateFlags.Rotate180); return r; }
        return new ComponentTemplate { Edges = R(Edges), Intensity = R(Intensity) };
    }

    /// <summary>Mapa de correlación combinado: mínimo de los modos activos (exige que todos coincidan).</summary>
    public (double score, Point loc) MatchIn(ComponentTemplate search)
    {
        Mat? combined = null;
        foreach (var (s, t) in new[] { (search.Edges, Edges), (search.Intensity, Intensity) })
        {
            if (s is null || t is null) continue;
            var res = new Mat();
            Cv2.MatchTemplate(s, t, res, TemplateMatchModes.CCoeffNormed);
            if (combined is null) combined = res;
            else { Cv2.Min(combined, res, combined); res.Dispose(); }
        }
        if (combined is null) return (0, default);
        using (combined)
        {
            Cv2.MinMaxLoc(combined, out _, out double max, out _, out Point loc);
            return (max, loc);
        }
    }

    public void Dispose() { Edges?.Dispose(); Intensity?.Dispose(); }
}

public sealed class ComponentModel : IDisposable, ITeachDiagnostics
{
    public required ComponentTemplate Template { get; init; }
    public required ComponentTemplate Template180 { get; init; }
    public double SelfSymmetry { get; init; }
    public string? Warning { get; init; }
    public void Dispose() { Template.Dispose(); Template180.Dispose(); }
}

/// <summary>
/// Componente genérico: presencia + desplazamiento por correlación con la golden y, opcionalmente,
/// polaridad: si el patrón girado 180° coincide claramente mejor, el componente está invertido.
/// </summary>
public sealed class ComponentInspector : RoiInspectorBase<ComponentParams, ComponentModel>
{
    public override RoiType Type => RoiType.Component;
    public override int GetMargin(Roi roi) => Math.Max(1, (roi.Params as ComponentParams)?.SearchMarginPx ?? 8);

    protected override ComponentModel TeachCore(RoiTeachContext ctx, ComponentParams p)
    {
        using var inner = new Mat(ctx.Gray, ctx.InnerRect);
        var tpl = ComponentTemplate.From(inner, p.MatchMode);
        var tpl180 = tpl.Rotate180();
        double sym = tpl180.MatchIn(tpl).score;
        Cv2.MeanStdDev(inner, out _, out var sd);
        string? warn = null;
        if (sd.Val0 < 3) warn = "la zona no tiene textura: el patrón no es discriminante";
        else if (p.CheckPolarity && sym > 1 - p.PolarityMargin * 1.5)
            warn = $"el componente es casi simétrico (sim. 180° = {sym:0.00}): la polaridad no se puede distinguir; incluya la marca de pin 1";
        return new ComponentModel { Template = tpl, Template180 = tpl180, SelfSymmetry = sym, Warning = warn };
    }

    protected override void InspectCore(RoiInspectContext ctx, ComponentParams p, ComponentModel g, RoiResult r)
    {
        using var gray = new Mat();
        Cv2.CvtColor(ctx.Crop, gray, ColorConversionCodes.BGR2GRAY);
        using var search = ComponentTemplate.From(gray, p.MatchMode);
        var (score, loc) = g.Template.MatchIn(search);
        var inner = ctx.Golden.InnerRect;
        double dx = loc.X - inner.X, dy = loc.Y - inner.Y;
        double offset = Math.Sqrt(dx * dx + dy * dy);

        r.Metrics["Score"] = Math.Round(score, 3);
        r.Metrics["Desplaz_px"] = Math.Round(offset, 2);

        var fails = new List<string>();
        if (p.CheckPolarity)
        {
            var (score180, _) = g.Template180.MatchIn(search);
            r.Metrics["Score180"] = Math.Round(score180, 3);
            if (score180 >= p.MinScore && score180 > score + p.PolarityMargin)
                fails.Add($"polaridad invertida (180°: {score180:0.00} vs {score:0.00})");
        }
        if (fails.Count == 0)
        {
            if (score < p.MinScore) fails.Add($"ausente/distinto (score {score:0.00})");
            else if (offset > p.MaxOffsetPx) fails.Add($"desplazado {offset:0.#}px");
        }

        r.Pass = fails.Count == 0;
        r.Message = r.Pass ? $"OK score {score:0.00}" : string.Join(", ", fails);
        if (!r.Pass) r.DefectPoints.Add(ctx.ToGolden(inner.X + inner.Width / 2.0, inner.Y + inner.Height / 2.0));
    }
}

public sealed class AnomalyModel : IDisposable
{
    /// <summary>Mínimo y máximo local (por canal) de la golden en la vecindad de tolerancia.</summary>
    public required Mat Low { get; init; }
    public required Mat High { get; init; }
    public void Dispose() { Low.Dispose(); High.Dispose(); }
}

/// <summary>
/// Diferencias contra la golden con tolerancia de posición (técnica mín/máx local):
/// un píxel es defecto si en algún canal queda fuera de [mín_local − umbral, máx_local + umbral]
/// de la golden. Detecta faltantes, objetos extraños, daños o puentes sin necesidad de
/// programar cada caso, y tolera desalineación de ±TolerancePx y desenfoque.
/// </summary>
public sealed class AnomalyInspector : RoiInspectorBase<AnomalyParams, AnomalyModel>
{
    public override RoiType Type => RoiType.Anomaly;
    public override int GetMargin(Roi roi) => 2 + ((roi.Params as AnomalyParams)?.TolerancePx ?? 2);

    protected override AnomalyModel TeachCore(RoiTeachContext ctx, AnomalyParams p)
    {
        using var k = Morphology.Ellipse(2 * Math.Max(0, p.TolerancePx) + 1);
        var low = new Mat();
        var high = new Mat();
        Cv2.Erode(ctx.Crop, low, k);
        Cv2.Dilate(ctx.Crop, high, k);
        return new AnomalyModel { Low = low, High = high };
    }

    protected override void InspectCore(RoiInspectContext ctx, AnomalyParams p, AnomalyModel g, RoiResult r)
    {
        var thr = Scalar.All(p.DiffThreshold);
        using var lo = new Mat();
        using var hi = new Mat();
        Cv2.Subtract(g.Low, thr, lo);   // saturado en 0
        Cv2.Add(g.High, thr, hi);       // saturado en 255
        using var inRange = new Mat();
        Cv2.InRange(ctx.Crop, lo, hi, inRange);
        using var defect = new Mat();
        Cv2.BitwiseNot(inRange, defect);
        Cv2.BitwiseAnd(defect, ctx.Mask, defect);
        using (var notGlare = new Mat())
        {
            Cv2.BitwiseNot(ctx.GlareMask, notGlare);
            Cv2.BitwiseAnd(defect, notGlare, defect);
        }
        using (var k = Morphology.Ellipse(3)) Cv2.MorphologyEx(defect, defect, MorphTypes.Open, k);

        int roiArea = Math.Max(1, ctx.Golden.MaskArea);
        double glare = Cv2.CountNonZero(ctx.GlareMask) / (double)roiArea;
        int count = 0, maxArea = 0, total = 0;
        using (var labels = new Mat())
        using (var stats = new Mat())
        using (var cents = new Mat())
        {
            int n = Cv2.ConnectedComponentsWithStats(defect, labels, stats, cents, PixelConnectivity.Connectivity8);
            for (int i = 1; i < n; i++)
            {
                int a = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
                if (a < p.MinDefectAreaPx) continue;
                count++; total += a; maxArea = Math.Max(maxArea, a);
                r.DefectPoints.Add(ctx.ToGolden(cents.At<double>(i, 0), cents.At<double>(i, 1)));
            }
        }

        r.Metrics["Defectos"] = count;
        r.Metrics["AreaMax_px"] = maxArea;
        r.Metrics["AreaTotal_px"] = total;
        r.Metrics["Reflejo"] = Math.Round(glare, 3);

        var fails = new List<string>();
        if (glare > p.MaxUnknownFraction) fails.Add($"reflejo tapa {glare:P0}");
        if (count > 0) fails.Add($"{count} diferencia(s) con la golden (máx {maxArea}px)");
        r.Pass = fails.Count == 0;
        r.Message = r.Pass ? "OK sin diferencias" : string.Join(", ", fails);
    }
}

public sealed class ColorModel
{
    public required Vec3d Lab { get; init; }
}

/// <summary>Color medio (CIELAB) dentro de la forma, comparado con la golden mediante ΔE76.</summary>
public sealed class ColorInspector : RoiInspectorBase<ColorParams, ColorModel>
{
    public override RoiType Type => RoiType.Color;

    protected override ColorModel TeachCore(RoiTeachContext ctx, ColorParams p) =>
        new() { Lab = MeanLab(ctx.Crop, ctx.Mask) };

    protected override void InspectCore(RoiInspectContext ctx, ColorParams p, ColorModel g, RoiResult r)
    {
        using var valid = new Mat();
        using (var notGlare = new Mat())
        {
            Cv2.BitwiseNot(ctx.GlareMask, notGlare);
            Cv2.BitwiseAnd(ctx.Mask, notGlare, valid);
        }
        if (Cv2.CountNonZero(valid) < Math.Max(5, ctx.Golden.MaskArea / 2))
        {
            r.Pass = false; r.Message = "reflejo tapa la zona de color"; return;
        }
        var lab = MeanLab(ctx.Crop, valid);
        double dE = Math.Sqrt(Math.Pow(lab.Item0 - g.Lab.Item0, 2) + Math.Pow(lab.Item1 - g.Lab.Item1, 2) +
                              Math.Pow(lab.Item2 - g.Lab.Item2, 2));
        r.Metrics["DeltaE"] = Math.Round(dE, 2);
        r.Metrics["L"] = Math.Round(lab.Item0, 1);
        r.Metrics["a"] = Math.Round(lab.Item1, 1);
        r.Metrics["b"] = Math.Round(lab.Item2, 1);
        r.Pass = dE <= p.MaxDeltaE;
        r.Message = r.Pass ? $"OK ΔE {dE:0.0}" : $"color distinto (ΔE {dE:0.0})";
        if (!r.Pass)
        {
            var inner = ctx.Golden.InnerRect;
            r.DefectPoints.Add(ctx.ToGolden(inner.X + inner.Width / 2.0, inner.Y + inner.Height / 2.0));
        }
    }

    /// <summary>Lab en unidades CIE: L 0-100, a/b ≈ -128..127.</summary>
    private static Vec3d MeanLab(Mat bgr, Mat mask)
    {
        using var lab = new Mat();
        Cv2.CvtColor(bgr, lab, ColorConversionCodes.BGR2Lab);
        var m = Cv2.Mean(lab, mask);
        return new Vec3d(m.Val0 * 100.0 / 255.0, m.Val1 - 128, m.Val2 - 128);
    }
}
