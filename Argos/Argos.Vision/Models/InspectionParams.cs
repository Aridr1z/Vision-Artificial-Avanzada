using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Argos.Vision.Models;

/// <summary>Qué se inspecciona dentro de la ROI.</summary>
public enum RoiType
{
    /// <summary>Cordón/línea de pasta térmica: se verifica continuidad.</summary>
    PasteLine,
    /// <summary>Punto de pasta térmica: se verifica área suficiente.</summary>
    PasteDot,
    /// <summary>Tornillo (o componente): presencia por correlación con la golden.</summary>
    Screw,
    /// <summary>Zona usada solo para el registro (alineación). No se inspecciona.</summary>
    RegistrationArea,
    /// <summary>Componente: presencia, desplazamiento y (opcional) polaridad/orientación.</summary>
    Component,
    /// <summary>Diferencias contra la golden: faltantes, objetos extraños, daños, puentes...</summary>
    Anomaly,
    /// <summary>Color del componente (LED, cable, componente equivocado) por ΔE en Lab.</summary>
    Color
}

public enum MatchMode { Both, Edges, Intensity }

public enum ColorChannel { Gray, Saturation, Value, Blue, Green, Red }

public enum Polarity
{
    /// <summary>La pasta es más clara que el fondo.</summary>
    Brighter,
    /// <summary>La pasta es más oscura que el fondo.</summary>
    Darker
}

public enum ThresholdMode
{
    /// <summary>Umbral de Otsu calculado en la golden (recomendado, la imagen se normaliza a la golden).</summary>
    AutoFromGolden,
    Manual
}

/// <summary>Pincelada circular del usuario (coordenadas de la golden).</summary>
public readonly record struct PasteMark(float X, float Y, float Radius, bool IsPaste);

/// <summary>Cómo separar la pasta del fondo dentro de la ROI.</summary>
[TypeConverter(typeof(ExpandableObjectConverter))]
public sealed class SegmentationParams
{
    [Description("Canal de color donde la pasta contrasta mejor con el fondo. En PCB verde, Saturation (pasta=gris) suele funcionar muy bien.")]
    public ColorChannel Channel { get; set; } = ColorChannel.Gray;

    [Description("Brighter si la pasta es más clara que el fondo en el canal elegido.")]
    public Polarity Polarity { get; set; } = Polarity.Brighter;

    public ThresholdMode ThresholdMode { get; set; } = ThresholdMode.AutoFromGolden;

    [Description("Umbral 0-255 si ThresholdMode = Manual.")]
    public int ManualThreshold { get; set; } = 128;

    [Description("Tamaño (px) de la apertura morfológica para quitar ruido. 0 = desactivado.")]
    public int OpenSize { get; set; } = 3;

    [Description("Manchas de pasta menores a esta área (px) se descartan como ruido.")]
    public int MinBlobArea { get; set; } = 15;

    [Description("Compensar sombras: compara cada píxel con el fondo de su alrededor en lugar de usar un nivel fijo para toda la zona. No se usa con umbral Manual.")]
    public bool CorrectShadows { get; set; } = true;

    [Description("Descartar restos mucho más finos que la pasta (pistas o rebabas metálicas).")]
    public bool IgnoreThinParts { get; set; } = true;

    [Description("-50 a 50. Positivo = detecta más pasta; negativo = detecta menos.")]
    public int Sensitivity { get; set; } = 0;

    /// <summary>Marcas del usuario sobre la golden: qué es pasta y qué no. Si hay marcas de pasta, mandan sobre el umbral.</summary>
    [Browsable(false)]
    public List<PasteMark> Marks { get; set; } = new();

    public override string ToString() => $"{Channel}, {Polarity}, {ThresholdMode}";
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(PasteLineParams), "pasteLine")]
[JsonDerivedType(typeof(PasteDotParams), "pasteDot")]
[JsonDerivedType(typeof(ScrewParams), "screw")]
[JsonDerivedType(typeof(RegistrationAreaParams), "registration")]
[JsonDerivedType(typeof(ComponentParams), "component")]
[JsonDerivedType(typeof(AnomalyParams), "anomaly")]
[JsonDerivedType(typeof(ColorParams), "color")]
[TypeConverter(typeof(ExpandableObjectConverter))]
public abstract class InspectionParams
{
    [JsonIgnore, Browsable(false)]
    public abstract RoiType TargetType { get; }

    /// <summary>Fábrica de parámetros por defecto para cada tipo de ROI.</summary>
    public static InspectionParams CreateDefault(RoiType type) => type switch
    {
        RoiType.PasteLine => new PasteLineParams(),
        RoiType.PasteDot => new PasteDotParams(),
        RoiType.Screw => new ScrewParams(),
        RoiType.RegistrationArea => new RegistrationAreaParams(),
        RoiType.Component => new ComponentParams(),
        RoiType.Anomaly => new AnomalyParams(),
        RoiType.Color => new ColorParams(),
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };
}

public sealed class PasteLineParams : InspectionParams
{
    public override RoiType TargetType => RoiType.PasteLine;

    public SegmentationParams Segmentation { get; set; } = new();

    [Description("Fracción mínima (0-1) del recorrido de la línea golden que debe estar cubierta por pasta.")]
    public double MinCoverage { get; set; } = 0.95;

    [Description("Hueco máximo permitido (px a lo largo del recorrido). Un corte real mide ≈ hueco + 2·Tolerancia.")]
    public int MaxGapPx { get; set; } = 4;

    [Description("Distancia (px) que se tolera entre el eje golden y la pasta de la imagen.")]
    public int TolerancePx { get; set; } = 2;

    [Description("Si es verdadero, la línea debe tener el mismo número de tramos conectados que la golden (detecta cortes finos).")]
    public bool RequireContinuity { get; set; } = true;

    [Description("Ancho medio mínimo relativo a la golden (0-1).")]
    public double MinWidthRatio { get; set; } = 0.5;

    [Description("Fracción máxima del recorrido tapada por reflejos; si se supera, FAIL por no poder verificar.")]
    public double MaxUnknownFraction { get; set; } = 0.10;

    public override string ToString() => $"Cobertura≥{MinCoverage:P0}, hueco≤{MaxGapPx}px";
}

public sealed class PasteDotParams : InspectionParams
{
    public override RoiType TargetType => RoiType.PasteDot;

    public SegmentationParams Segmentation { get; set; } = new();

    [Description("Área mínima relativa a la golden (0.7 = al menos el 70 % del área golden).")]
    public double MinAreaRatio { get; set; } = 0.7;

    [Description("Área máxima relativa a la golden (exceso de pasta). 0 = sin límite.")]
    public double MaxAreaRatio { get; set; } = 1.8;

    [Description("Porcentaje mínimo de la ROI cubierto por pasta (0-100). 0 = no se usa.")]
    public double MinFillPercent { get; set; } = 0;

    [Description("Desplazamiento máximo del centro de la pasta respecto a la golden (px). 0 = no se usa.")]
    public double MaxCentroidOffsetPx { get; set; } = 0;

    [Description("Fracción máxima de la pasta golden tapada por reflejos.")]
    public double MaxUnknownFraction { get; set; } = 0.15;

    public override string ToString() => $"Área {MinAreaRatio:P0}-{MaxAreaRatio:P0} golden";
}

public sealed class ScrewParams : InspectionParams
{
    public override RoiType TargetType => RoiType.Screw;

    [Description("Correlación mínima (0-1) con la golden para dar el tornillo como presente.")]
    public double MinScore { get; set; } = 0.55;

    [Description("Margen de búsqueda alrededor de la ROI (px) para absorber pequeños errores de alineación.")]
    public int SearchMarginPx { get; set; } = 8;

    [Description("Desplazamiento máximo permitido del tornillo (px).")]
    public double MaxOffsetPx { get; set; } = 6;

    [Description("Comparar bordes (gradiente) en lugar de intensidad: más robusto a cambios de iluminación y reflejos.")]
    public bool UseEdges { get; set; } = true;

    public override string ToString() => $"Score≥{MinScore:0.00}";
}

public sealed class RegistrationAreaParams : InspectionParams
{
    public override RoiType TargetType => RoiType.RegistrationArea;
    public override string ToString() => "Zona de alineación";
}

public sealed class ComponentParams : InspectionParams
{
    public override RoiType TargetType => RoiType.Component;

    [Description("Correlación mínima (0-1) con la golden para dar el componente como presente.")]
    public double MinScore { get; set; } = 0.6;

    [Description("Margen de búsqueda alrededor de la ROI (px).")]
    public int SearchMarginPx { get; set; } = 8;

    [Description("Desplazamiento máximo permitido (px).")]
    public double MaxOffsetPx { get; set; } = 6;

    [Description("Edges: bordes (robusto a iluminación). Intensity: niveles de gris (detecta cambios de color/relleno). Both: exige ambos (recomendado).")]
    public MatchMode MatchMode { get; set; } = MatchMode.Both;

    [Description("Verificar polaridad/orientación: falla si el componente coincide mejor girado 180° (IC, diodo, electrolítico).")]
    public bool CheckPolarity { get; set; } = false;

    [Description("Cuánto mejor (score) debe coincidir girado 180° para considerarlo invertido.")]
    public double PolarityMargin { get; set; } = 0.08;

    public override string ToString() => $"Score≥{MinScore:0.00}{(CheckPolarity ? ", polaridad" : "")}";
}

public sealed class AnomalyParams : InspectionParams
{
    public override RoiType TargetType => RoiType.Anomaly;

    [Description("Diferencia de nivel (0-255) por encima del rango local de la golden para considerar un píxel distinto.")]
    public int DiffThreshold { get; set; } = 40;

    [Description("Tolerancia de posición (px): cada píxel se compara con el mín/máx de la golden en esa vecindad. Absorbe desalineación y desenfoque.")]
    public int TolerancePx { get; set; } = 2;

    [Description("Área mínima (px) de una mancha de diferencias para considerarla defecto.")]
    public int MinDefectAreaPx { get; set; } = 40;

    [Description("Fracción máxima de la ROI tapada por reflejos.")]
    public double MaxUnknownFraction { get; set; } = 0.3;

    public override string ToString() => $"Dif>{DiffThreshold}, área≥{MinDefectAreaPx}px";
}

public sealed class ColorParams : InspectionParams
{
    public override RoiType TargetType => RoiType.Color;

    [Description("Diferencia de color máxima ΔE (CIE76) respecto a la golden. ~2 apenas perceptible, >10 claramente distinto.")]
    public double MaxDeltaE { get; set; } = 12;

    public override string ToString() => $"ΔE≤{MaxDeltaE:0.#}";
}
