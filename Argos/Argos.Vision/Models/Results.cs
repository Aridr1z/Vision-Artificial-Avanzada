namespace Argos.Vision.Models;

public enum InspectionStatus { Pass, Fail, Error }

public sealed class RoiResult
{
    public string RoiName { get; init; } = "";
    public RoiType Type { get; init; }
    public bool Pass { get; set; }
    public string Message { get; set; } = "";
    public Dictionary<string, double> Metrics { get; } = new();
    /// <summary>Ubicación de defectos (huecos, etc.) en coordenadas golden.</summary>
    public List<RoiPoint> DefectPoints { get; } = new();
    public double ElapsedMs { get; set; }
}

public sealed class RegistrationResult
{
    public bool Success { get; set; }
    public string Method { get; set; } = "";
    public double Dx { get; set; }
    public double Dy { get; set; }
    public double AngleDeg { get; set; }
    public double Scale { get; set; } = 1;
    public int Inliers { get; set; }
    public double Quality { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>Lo que el análisis del histograma encontró y qué correcciones decidió aplicar.</summary>
public sealed class PhotometricReport
{
    public double GoldenMean { get; set; }
    public double TestMean { get; set; }
    public double GoldenStd { get; set; }
    public double TestStd { get; set; }
    public double SaturatedPercent { get; set; }
    public double NonUniformity { get; set; }
    public double HistogramDistance { get; set; }
    public List<string> Actions { get; } = new();
    public override string ToString() => Actions.Count == 0 ? "Sin corrección" : string.Join("; ", Actions);
}

public sealed class InspectionResult
{
    public string FilePath { get; init; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public InspectionStatus Status { get; set; }
    public RegistrationResult Registration { get; set; } = new();
    public PhotometricReport Photometric { get; set; } = new();
    public List<RoiResult> Rois { get; } = new();
    public double ElapsedMs { get; set; }
    public string? Error { get; set; }

    public IEnumerable<RoiResult> FailedRois => Rois.Where(r => !r.Pass);

    public string Summary => Status switch
    {
        InspectionStatus.Error => Error ?? "Error",
        _ when !Registration.Success => "Registro fallido: " + Registration.Message,
        InspectionStatus.Fail => string.Join(" | ", FailedRois.Select(r => $"{r.RoiName}: {r.Message}")),
        _ => "OK"
    };
}
