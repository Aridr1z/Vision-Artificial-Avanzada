using System.Globalization;
using System.Text;
using Argos.Vision.Models;

namespace Argos.Vision.Pipeline;

/// <summary>
/// Escribe dos CSV: uno por imagen y otro de detalle por ROI. Lo usa un único hilo (el escritor
/// del lote), por eso no necesita sincronización.
/// </summary>
public sealed class ResultCsvWriter : IDisposable
{
    private readonly StreamWriter _main;
    private readonly StreamWriter _detail;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public ResultCsvWriter(string path)
    {
        _main = new StreamWriter(path, false, new UTF8Encoding(true));
        _detail = new StreamWriter(Path.ChangeExtension(path, null) + "_detalle_roi.csv", false, new UTF8Encoding(true));
        _main.WriteLine("Archivo;Resultado;Registro;Metodo;dx_px;dy_px;Angulo_deg;Escala;Inliers;Luminancia;Tiempo_ms;Motivo");
        _detail.WriteLine("Archivo;ROI;Tipo;Resultado;Mensaje;Metricas");
    }

    public void Write(InspectionResult r)
    {
        var reg = r.Registration;
        _main.WriteLine(string.Join(";",
            Esc(r.FileName), r.Status, reg.Success ? "OK" : "FALLO", Esc(reg.Method),
            F(reg.Dx), F(reg.Dy), F(reg.AngleDeg, "0.000"), F(reg.Scale, "0.0000"), reg.Inliers,
            Esc(r.Photometric.ToString()), F(r.ElapsedMs, "0"), Esc(r.Status == InspectionStatus.Pass ? "" : r.Summary)));
        foreach (var roi in r.Rois)
        {
            var metrics = string.Join(" ", roi.Metrics.Select(kv => $"{kv.Key}={kv.Value.ToString(Inv)}"));
            _detail.WriteLine(string.Join(";", Esc(r.FileName), Esc(roi.RoiName), roi.Type,
                roi.Pass ? "PASS" : "FAIL", Esc(roi.Message), Esc(metrics)));
        }
    }

    private static string F(double v, string fmt = "0.0") => v.ToString(fmt, Inv);
    private static string Esc(string s) => s.Contains(';') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public void Dispose()
    {
        _main.Dispose();
        _detail.Dispose();
    }
}
