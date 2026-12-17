using Argos.Vision.Models;

namespace Argos.UI;

public enum Tolerance { Strict, Normal, Flexible }

internal sealed record RoiTypeInfo(RoiType Type, string Title, string Description, string Glyph, Color Color,
    string Prefix, RoiShape DefaultShape, string DrawHint);

/// <summary>
/// Traduce los tipos técnicos a lenguaje de usuario y ofrece niveles de tolerancia simples
/// (Estricta / Normal / Flexible) que ajustan por dentro los parámetros técnicos.
/// </summary>
internal static class RoiCatalog
{
    public static readonly RoiTypeInfo[] Inspectable =
    {
        new(RoiType.Component, "Componente", "Que esté y bien orientado", "▣", Color.FromArgb(3, 131, 135), "Componente", RoiShape.Rectangle,
            "Encierra el componente completo (incluye la marca de pin 1 si debe revisarse la orientación)."),
        new(RoiType.Anomaly, "Buscar diferencias", "Faltantes, objetos extraños, daños", "≠", Color.FromArgb(209, 52, 56), "Diferencias", RoiShape.Rectangle,
            "Encierra una zona: se avisará de faltantes, objetos extraños o daños dentro de ella."),
        new(RoiType.PasteLine, "Pasta en línea", "Que el cordón sea continuo", "〰", Color.FromArgb(194, 57, 179), "Linea", RoiShape.Polygon,
            "Rodea la línea de pasta dejando un poco de fondo a los lados. Para líneas en L usa Polígono."),
        new(RoiType.PasteDot, "Punto de pasta", "Que haya suficiente pasta", "●", Color.FromArgb(202, 80, 16), "Punto", RoiShape.Circle,
            "Rodea el punto de pasta dejando un poco de fondo alrededor."),
        new(RoiType.Screw, "Tornillo", "Que el tornillo esté puesto", "⊕", Color.FromArgb(0, 120, 212), "Tornillo", RoiShape.Circle,
            "Encierra la cabeza del tornillo."),
        new(RoiType.Color, "Color", "LED o cable del color correcto", "◐", Color.FromArgb(73, 130, 5), "Color", RoiShape.Rectangle,
            "Encierra solo la parte con el color a revisar, sin fondo."),
    };

    public static readonly RoiTypeInfo Board = new(RoiType.RegistrationArea, "Zona de la placa", "Se usa para enderezar la imagen",
        "⌖", Color.FromArgb(184, 134, 11), "Placa", RoiShape.Rectangle,
        "Dibuja un rectángulo que encierre solo la placa, sin el palet de metal.");

    public static RoiTypeInfo Get(RoiType type) =>
        type == RoiType.RegistrationArea ? Board : Inspectable.First(i => i.Type == type);

    public static string ShapeName(RoiShape s) => s switch
    {
        RoiShape.Rectangle => "Rectángulo", RoiShape.Circle => "Círculo", RoiShape.Ellipse => "Elipse",
        RoiShape.Triangle => "Triángulo", _ => "Polígono"
    };

    public static string ToleranceName(Tolerance t) => t switch
    {
        Tolerance.Strict => "Estricta", Tolerance.Normal => "Normal", _ => "Flexible"
    };

    public static string ToleranceHelp(Tolerance t) => t switch
    {
        Tolerance.Strict => "Rechaza ante la mínima diferencia. Puede dar falsos rechazos.",
        Tolerance.Normal => "Equilibrio recomendado para empezar.",
        _ => "Acepta más variación. Úsala si hay falsos rechazos por iluminación."
    };

    /// <summary>Aplica un nivel de tolerancia a los parámetros técnicos de la zona.</summary>
    public static void Apply(Roi roi, Tolerance t)
    {
        int i = (int)t; // 0 estricta, 1 normal, 2 flexible
        switch (roi.Params)
        {
            case PasteLineParams p:
                p.MinCoverage = new[] { 0.98, 0.95, 0.90 }[i];
                p.MaxGapPx = new[] { 2, 4, 8 }[i];
                p.MinWidthRatio = new[] { 0.7, 0.5, 0.35 }[i];
                break;
            case PasteDotParams p:
                p.MinAreaRatio = new[] { 0.85, 0.7, 0.55 }[i];
                p.MaxAreaRatio = new[] { 1.4, 1.8, 2.5 }[i];
                break;
            case ScrewParams p:
                p.MinScore = new[] { 0.7, 0.55, 0.45 }[i];
                break;
            case ComponentParams p:
                p.MinScore = new[] { 0.75, 0.6, 0.5 }[i];
                p.MaxOffsetPx = new[] { 4, 6, 10 }[i];
                break;
            case AnomalyParams p:
                p.DiffThreshold = new[] { 30, 40, 55 }[i];
                p.MinDefectAreaPx = new[] { 25, 40, 80 }[i];
                break;
            case ColorParams p:
                p.MaxDeltaE = new[] { 8, 12, 20 }[i];
                break;
        }
    }

    /// <summary>Qué nivel corresponde a los parámetros actuales, o null si se tocaron a mano.</summary>
    public static Tolerance? Detect(Roi roi)
    {
        foreach (var t in Enum.GetValues<Tolerance>())
        {
            var probe = new Roi { Type = roi.Type };
            Apply(probe, t);
            if (Matches(roi.Params, probe.Params)) return t;
        }
        return null;
    }

    private static bool Matches(InspectionParams? a, InspectionParams? b) => (a, b) switch
    {
        (PasteLineParams x, PasteLineParams y) => x.MinCoverage == y.MinCoverage && x.MaxGapPx == y.MaxGapPx && x.MinWidthRatio == y.MinWidthRatio,
        (PasteDotParams x, PasteDotParams y) => x.MinAreaRatio == y.MinAreaRatio && x.MaxAreaRatio == y.MaxAreaRatio,
        (ScrewParams x, ScrewParams y) => x.MinScore == y.MinScore,
        (ComponentParams x, ComponentParams y) => x.MinScore == y.MinScore && x.MaxOffsetPx == y.MaxOffsetPx,
        (AnomalyParams x, AnomalyParams y) => x.DiffThreshold == y.DiffThreshold && x.MinDefectAreaPx == y.MinDefectAreaPx,
        (ColorParams x, ColorParams y) => x.MaxDeltaE == y.MaxDeltaE,
        _ => false
    };
}
