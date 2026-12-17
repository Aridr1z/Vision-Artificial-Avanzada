using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Inspection;

public sealed class ScrewModel : IDisposable, ITeachDiagnostics
{
    public required Mat Template { get; init; }
    public string? Warning { get; init; }
    public void Dispose() => Template.Dispose();
}

/// <summary>
/// Tornillo: correlación normalizada (NCC) del patrón golden dentro de una zona de búsqueda.
/// Con UseEdges se comparan magnitudes de gradiente, lo que tolera cambios de brillo y reflejos.
/// </summary>
public sealed class ScrewInspector : RoiInspectorBase<ScrewParams, ScrewModel>
{
    public override RoiType Type => RoiType.Screw;
    public override int GetMargin(Roi roi) => Math.Max(1, (roi.Params as ScrewParams)?.SearchMarginPx ?? 8);

    protected override ScrewModel TeachCore(RoiTeachContext ctx, ScrewParams p)
    {
        using var inner = new Mat(ctx.Gray, ctx.InnerRect);
        var tpl = Feature(inner, p.UseEdges);
        Cv2.MeanStdDev(tpl, out _, out var sd);
        return new ScrewModel
        {
            Template = tpl,
            Warning = sd.Val0 < 2 ? "la zona del tornillo no tiene textura: el patrón no es discriminante" : null
        };
    }

    protected override void InspectCore(RoiInspectContext ctx, ScrewParams p, ScrewModel g, RoiResult r)
    {
        using var gray = new Mat();
        Cv2.CvtColor(ctx.Crop, gray, ColorConversionCodes.BGR2GRAY);
        using var search = Feature(gray, p.UseEdges);
        using var res = new Mat();
        Cv2.MatchTemplate(search, g.Template, res, TemplateMatchModes.CCoeffNormed);
        Cv2.MinMaxLoc(res, out _, out double score, out _, out Point loc);

        var inner = ctx.Golden.InnerRect;
        double dx = loc.X - inner.X, dy = loc.Y - inner.Y;
        double offset = Math.Sqrt(dx * dx + dy * dy);

        r.Metrics["Score"] = Math.Round(score, 3);
        r.Metrics["Desplaz_px"] = Math.Round(offset, 2);

        var fails = new List<string>();
        if (score < p.MinScore) fails.Add($"ausente/distinto (score {score:0.00})");
        else if (offset > p.MaxOffsetPx) fails.Add($"desplazado {offset:0.#}px");

        r.Pass = fails.Count == 0;
        r.Message = r.Pass ? $"OK score {score:0.00}" : string.Join(", ", fails);
        if (!r.Pass)
            r.DefectPoints.Add(ctx.ToGolden(inner.X + inner.Width / 2.0, inner.Y + inner.Height / 2.0));
    }

    internal static Mat Feature(Mat gray, bool edges)
    {
        var f = new Mat();
        if (!edges)
        {
            gray.ConvertTo(f, MatType.CV_32F);
            return f;
        }
        using var blur = new Mat();
        Cv2.GaussianBlur(gray, blur, new Size(3, 3), 0);
        using var gx = new Mat();
        using var gy = new Mat();
        Cv2.Sobel(blur, gx, MatType.CV_32F, 1, 0);
        Cv2.Sobel(blur, gy, MatType.CV_32F, 0, 1);
        Cv2.Magnitude(gx, gy, f);
        return f;
    }
}
