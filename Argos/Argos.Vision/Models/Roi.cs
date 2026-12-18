using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Argos.Vision.Models;

/// <summary>Región de interés definida sobre la golden board.</summary>
public sealed class Roi
{
    private RoiType _type;

    [Category("General")]
    public string Name { get; set; } = "ROI";

    [Category("General"), ReadOnly(true)]
    public RoiShape Shape { get; set; } = RoiShape.Rectangle;

    /// <summary>Al cambiar el tipo se crean los parámetros por defecto de ese tipo.</summary>
    [Category("General")]
    public RoiType Type
    {
        get => _type;
        set
        {
            _type = value;
            if (Params is null || Params.TargetType != value)
                Params = InspectionParams.CreateDefault(value);
        }
    }

    [Category("General"), Description("Las ROIs deshabilitadas no se inspeccionan.")]
    public bool Enabled { get; set; } = true;

    /// <summary>Bloqueada: la interfaz no permite moverla, deformarla ni borrarla por accidente.</summary>
    [Browsable(false)]
    public bool Locked { get; set; }

    [Browsable(false)]
    public List<RoiPoint> Points { get; set; } = new();

    [Category("Parámetros de inspección")]
    public InspectionParams? Params { get; set; }

    [JsonIgnore, Browsable(false)]
    public bool IsInspectable => Enabled && Type != RoiType.RegistrationArea;

    /// <summary>Ajustes de detección de pasta, o null si la zona no es de pasta.</summary>
    [JsonIgnore, Browsable(false)]
    public SegmentationParams? Segmentation => Params switch
    {
        PasteLineParams l => l.Segmentation,
        PasteDotParams d => d.Segmentation,
        _ => null
    };

    public Roi() => Params = InspectionParams.CreateDefault(_type);

    public void Translate(float dx, float dy)
    {
        for (int i = 0; i < Points.Count; i++)
            Points[i] = new RoiPoint(Points[i].X + dx, Points[i].Y + dy);
    }

    public override string ToString() => $"{Name} [{Type}, {Shape}]";
}
