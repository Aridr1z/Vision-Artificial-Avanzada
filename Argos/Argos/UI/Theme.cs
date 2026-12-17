namespace Argos.UI;

/// <summary>
/// Paleta y tipografía. Sigue la idea de ISA-101 (HMI de alto rendimiento): base neutra en grises,
/// un único color de acento para acciones y los colores fuertes reservados para el ESTADO
/// (verde = OK, rojo = defecto, ámbar = advertencia), siempre acompañados de texto o icono.
/// </summary>
internal static class Theme
{
    public static readonly Color Window = Color.FromArgb(243, 243, 243);
    public static readonly Color Surface = Color.White;
    public static readonly Color Border = Color.FromArgb(218, 218, 218);
    public static readonly Color Text = Color.FromArgb(32, 32, 32);
    public static readonly Color SubText = Color.FromArgb(96, 96, 96);
    public static readonly Color Disabled = Color.FromArgb(160, 160, 160);
    public static readonly Color Accent = Color.FromArgb(0, 103, 192);
    public static readonly Color AccentHover = Color.FromArgb(25, 117, 197);
    public static readonly Color AccentLight = Color.FromArgb(229, 241, 251);
    public static readonly Color Pass = Color.FromArgb(16, 124, 16);
    public static readonly Color PassLight = Color.FromArgb(223, 246, 221);
    public static readonly Color Fail = Color.FromArgb(196, 43, 28);
    public static readonly Color FailLight = Color.FromArgb(253, 231, 233);
    public static readonly Color Warn = Color.FromArgb(157, 93, 0);
    public static readonly Color WarnLight = Color.FromArgb(255, 244, 206);
    public static readonly Color CanvasBack = Color.FromArgb(32, 32, 32);

    public static readonly Font Base = new("Segoe UI", 9.5f);
    public static readonly Font Small = new("Segoe UI", 8.5f);
    public static readonly Font Bold = new("Segoe UI Semibold", 9.5f);
    public static readonly Font Title = new("Segoe UI Semibold", 11f);
    public static readonly Font Header = new("Segoe UI Semibold", 13f);
    public static readonly Font Verdict = new("Segoe UI", 30f, FontStyle.Bold);
    public static readonly Font Stat = new("Segoe UI Semibold", 16f);
    public static readonly Font Glyph = new("Segoe UI Symbol", 14f);
}
