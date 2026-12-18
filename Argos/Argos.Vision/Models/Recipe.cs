using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Argos.Vision.Models;

public enum RegistrationMethod
{
    /// <summary>Puntos característicos ORB + RANSAC; si falla, correlación de fase + ECC.</summary>
    Auto,
    /// <summary>Solo puntos característicos ORB + RANSAC.</summary>
    Features,
    /// <summary>Solo correlación de fase (traslación) + ECC (rotación fina).</summary>
    Ecc,
    /// <summary>Sin alineación (la imagen ya viene alineada).</summary>
    None
}

[TypeConverter(typeof(ExpandableObjectConverter))]
public sealed class RegistrationSettings
{
    [Description("Método de registro de imagen (IR) para alinear la imagen con la golden.")]
    public RegistrationMethod Method { get; set; } = RegistrationMethod.Auto;

    [Description("Ancho (px) al que se reduce la imagen para registrar. Menor = más rápido.")]
    public int WorkWidth { get; set; } = 1000;

    [Description("Número máximo de puntos ORB de la búsqueda completa (se usa solo si la rápida no da una alineación segura).")]
    public int MaxFeatures { get; set; } = 2500;

    [Description("Mínimo de correspondencias válidas (inliers) para aceptar el registro por puntos.")]
    public int MinInliers { get; set; } = 20;

    [Description("Rotación máxima aceptada (grados). Si se supera se considera registro fallido.")]
    public double MaxRotationDeg { get; set; } = 10;

    [Description("Traslación máxima aceptada (px a resolución completa).")]
    public double MaxTranslationPx { get; set; } = 400;

    [Description("Variación de escala máxima aceptada (0.05 = ±5 %).")]
    public double MaxScaleDeviation { get; set; } = 0.05;

    [Description("Refinar el resultado de los puntos con ECC (más preciso, algo más lento).")]
    public bool RefineWithEcc { get; set; } = false;

    public override string ToString() => $"{Method}, {WorkWidth}px";
}

public enum IlluminationNormalization
{
    /// <summary>El histograma decide: nada, ganancia/offset lineal o ecualización a la golden.</summary>
    Auto,
    None,
    GainOffset,
    HistogramMatch
}

[TypeConverter(typeof(ExpandableObjectConverter))]
public sealed class PreprocessSettings
{
    [Description("Normalización de luminancia respecto a la golden.")]
    public IlluminationNormalization Normalization { get; set; } = IlluminationNormalization.Auto;

    [Description("Corregir iluminación no uniforme (degradados por reflejo del palet) cuando el análisis lo detecte.")]
    public bool AutoFlatField { get; set; } = true;

    [Description("Falta de uniformidad (desv. relativa) a partir de la cual se aplica la corrección flat-field.")]
    public double FlatFieldTrigger { get; set; } = 0.06;

    [Description("Nivel de gris a partir del cual un píxel se considera saturado (reflejo especular).")]
    public int GlareThreshold { get; set; } = 245;

    [Description("Un píxel saturado es reflejo solo si en la golden era al menos esta cantidad más oscuro.")]
    public int GlareMargin { get; set; } = 25;

    public override string ToString() => $"{Normalization}, flat-field {(AutoFlatField ? "auto" : "no")}";
}

/// <summary>Receta: golden + ROIs + ajustes. Se guarda como JSON.</summary>
public sealed class Recipe
{
    [Category("Receta")]
    public string Name { get; set; } = "Nueva receta";

    [Category("Receta"), ReadOnly(true)]
    public string GoldenImagePath { get; set; } = "";

    [Category("Ajustes")]
    public RegistrationSettings Registration { get; set; } = new();

    [Category("Ajustes")]
    public PreprocessSettings Preprocess { get; set; } = new();

    [Browsable(false)]
    public List<Roi> Rois { get; set; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        AllowOutOfOrderMetadataProperties = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public void Save(string path)
    {
        var copy = Clone();
        // Ruta relativa si la golden está junto a la receta: la receta se puede mover de PC.
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        if (!string.IsNullOrEmpty(copy.GoldenImagePath) && Path.IsPathRooted(copy.GoldenImagePath))
        {
            var rel = Path.GetRelativePath(dir, copy.GoldenImagePath);
            if (!rel.StartsWith("..")) copy.GoldenImagePath = rel;
        }
        File.WriteAllText(path, JsonSerializer.Serialize(copy, JsonOptions));
    }

    public static Recipe Load(string path)
    {
        var recipe = JsonSerializer.Deserialize<Recipe>(File.ReadAllText(path), JsonOptions)
                     ?? throw new InvalidDataException("Receta vacía o inválida.");
        if (!string.IsNullOrEmpty(recipe.GoldenImagePath) && !Path.IsPathRooted(recipe.GoldenImagePath))
            recipe.GoldenImagePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, recipe.GoldenImagePath));
        return recipe;
    }

    /// <summary>Copia profunda: el lote trabaja sobre una instantánea inmutable de la receta.</summary>
    public Recipe Clone() =>
        JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(this, JsonOptions), JsonOptions)!;
}
