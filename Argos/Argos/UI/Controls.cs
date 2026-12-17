using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace Argos.UI;

internal static class Gfx
{
    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Botón plano: primario (acento), secundario (borde) o peligro.</summary>
internal sealed class FlatButton : Button
{
    public enum Kind { Primary, Secondary, Danger }
    private Kind _kind;

    public FlatButton(string text, Kind kind = Kind.Secondary)
    {
        Text = text;
        FlatStyle = FlatStyle.Flat;
        Font = kind == Kind.Primary ? Theme.Bold : Theme.Base;
        Cursor = Cursors.Hand;
        TextAlign = ContentAlignment.MiddleCenter;
        Margin = new Padding(0, 3, 6, 3);
        UseVisualStyleBackColor = false;
        SetKind(kind);
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Kind ButtonKind { get => _kind; set => SetKind(value); }

    private void SetKind(Kind kind)
    {
        _kind = kind;
        FlatAppearance.BorderSize = 1;
        switch (kind)
        {
            case Kind.Primary:
                BackColor = Theme.Accent; ForeColor = Color.White;
                FlatAppearance.BorderColor = Theme.Accent;
                FlatAppearance.MouseOverBackColor = Theme.AccentHover;
                break;
            case Kind.Danger:
                BackColor = Theme.Surface; ForeColor = Theme.Fail;
                FlatAppearance.BorderColor = Theme.Fail;
                FlatAppearance.MouseOverBackColor = Theme.FailLight;
                break;
            default:
                BackColor = Theme.Surface; ForeColor = Theme.Text;
                FlatAppearance.BorderColor = Theme.Border;
                FlatAppearance.MouseOverBackColor = Theme.AccentLight;
                break;
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        if (!Enabled) { BackColor = Theme.Window; FlatAppearance.BorderColor = Theme.Border; }
        else SetKind(_kind);
    }
}

/// <summary>Botón de opción (grupo exclusivo lo gestiona el dueño): segmentos de forma, tolerancia, modo.</summary>
internal sealed class ChoiceButton : Button
{
    private bool _checked;

    public ChoiceButton(string text, object? tag = null)
    {
        Text = text;
        Tag = tag;
        FlatStyle = FlatStyle.Flat;
        Font = Theme.Base;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 2, 4, 2);
        UseVisualStyleBackColor = false;
        FlatAppearance.BorderColor = Theme.Border;
        Apply();
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked { get => _checked; set { _checked = value; Apply(); } }

    private void Apply()
    {
        BackColor = _checked ? Theme.AccentLight : Theme.Surface;
        ForeColor = _checked ? Theme.Accent : Theme.Text;
        FlatAppearance.BorderColor = _checked ? Theme.Accent : Theme.Border;
        FlatAppearance.MouseOverBackColor = _checked ? Theme.AccentLight : Theme.Window;
        Font = _checked ? Theme.Bold : Theme.Base;
    }
}

/// <summary>Tarjeta grande con icono, título y descripción ("¿Qué quieres revisar?").</summary>
internal sealed class TileButton : Control
{
    private bool _checked, _hover;

    public TileButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 0, 6, 6);
        BackColor = Theme.Surface;
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = "";
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Description { get; set; } = "";
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color AccentColor { get; set; } = Theme.Accent;
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Checked { get => _checked; set { _checked = value; Invalidate(); } }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? Theme.Window);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Gfx.Rounded(r, 6);
        using (var bg = new SolidBrush(_checked ? Theme.AccentLight : _hover ? Theme.Window : Theme.Surface)) g.FillPath(bg, path);
        using (var pen = new Pen(_checked ? Theme.Accent : Theme.Border, _checked ? 2f : 1f)) g.DrawPath(pen, path);

        int s = (int)(Height * 0.5);
        var circle = new Rectangle(8, (Height - s) / 2, s, s);
        using (var cb = new SolidBrush(Color.FromArgb(30, AccentColor))) g.FillEllipse(cb, circle);
        TextRenderer.DrawText(g, Glyph, Theme.Glyph, circle, AccentColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int x = circle.Right + 8;
        var titleRect = new Rectangle(x, 6, Width - x - 6, Theme.Bold.Height + 2);
        TextRenderer.DrawText(g, Text, Theme.Bold, titleRect, Enabled ? Theme.Text : Theme.Disabled,
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        var descRect = new Rectangle(x, titleRect.Bottom, Width - x - 6, Height - titleRect.Bottom - 4);
        TextRenderer.DrawText(g, Description, Theme.Small, descRect, Theme.SubText,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }
}

public enum StepState { Locked, Pending, Done, Warning }

/// <summary>
/// Paso del asistente (acordeón): cabecera con número, título y estado; cuerpo plegable.
/// El estado se indica con icono + texto, no solo con color.
/// </summary>
internal sealed class StepPanel : FlowLayoutPanel
{
    private readonly StepHeader _header;
    public FlowLayoutPanel Body { get; }
    public int ContentWidth { get; }

    public event EventHandler? HeaderClicked;

    public StepPanel(int number, string title, int width)
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0, 0, 0, 6);
        BackColor = Theme.Surface;
        Padding = new Padding(1);

        _header = new StepHeader { Number = number, Title = title, Width = width - 2, Height = LogicalToDeviceUnits(54) };
        _header.Click += (_, _) => HeaderClicked?.Invoke(this, EventArgs.Empty);
        int pad = LogicalToDeviceUnits(14);
        ContentWidth = width - 2 - pad * 2;
        Body = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(pad, 0, pad, pad),
            Margin = Padding.Empty, BackColor = Theme.Surface, Visible = false
        };
        Controls.Add(_header);
        Controls.Add(Body);
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Expanded
    {
        get => Body.Visible;
        set { Body.Visible = value; _header.Expanded = value; }
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public StepState State { get => _header.State; set { _header.State = value; if (value == StepState.Locked) Expanded = false; } }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string StatusText { get => _header.Status; set => _header.Status = value; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    private sealed class StepHeader : Control
    {
        private bool _hover, _expanded;
        private StepState _state;
        private string _status = "";

        public StepHeader()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Margin = Padding.Empty;
        }

        public int Number { get; init; }
        public string Title { get; init; } = "";
        public StepState State { get => _state; set { _state = value; Cursor = value == StepState.Locked ? Cursors.No : Cursors.Hand; Invalidate(); } }
        public string Status { get => _status; set { _status = value; Invalidate(); } }
        public bool Expanded { get => _expanded; set { _expanded = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(_hover && _state != StepState.Locked ? Theme.Window : Theme.Surface);
            int d = LogicalToDeviceUnits(28);
            var c = new Rectangle(LogicalToDeviceUnits(12), (Height - d) / 2, d, d);
            Color circle = _state switch
            {
                StepState.Done => Theme.Pass,
                StepState.Warning => Theme.Warn,
                StepState.Locked => Theme.Disabled,
                _ => _expanded ? Theme.Accent : Theme.SubText
            };
            using (var b = new SolidBrush(circle)) g.FillEllipse(b, c);
            string mark = _state switch { StepState.Done => "✔", StepState.Warning => "!", _ => Number.ToString() };
            TextRenderer.DrawText(g, mark, Theme.Bold, c, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            int x = c.Right + LogicalToDeviceUnits(10);
            var fg = _state == StepState.Locked ? Theme.Disabled : Theme.Text;
            TextRenderer.DrawText(g, Title, Theme.Title, new Rectangle(x, LogicalToDeviceUnits(7), Width - x - 30, Theme.Title.Height + 2), fg, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            var sc = _state switch { StepState.Done => Theme.Pass, StepState.Warning => Theme.Warn, _ => Theme.SubText };
            TextRenderer.DrawText(g, _status, Theme.Small, new Rectangle(x, LogicalToDeviceUnits(30), Width - x - 30, Theme.Small.Height + 2), sc, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            if (_state != StepState.Locked)
                TextRenderer.DrawText(g, _expanded ? "▾" : "▸", Theme.Title, new Rectangle(Width - 28, 0, 22, Height), Theme.SubText, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        }
    }
}

/// <summary>Tarjeta de estadística (número grande + etiqueta).</summary>
internal sealed class StatCard : Control
{
    private string _value = "0";

    public StatCard(string label, Color color)
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Text = label;
        ValueColor = color;
        Margin = new Padding(0, 0, 6, 6);
    }

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color ValueColor { get; set; }
    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Value { get => _value; set { _value = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);
        using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(g, _value, Theme.Stat, new Rectangle(0, 4, Width, Height / 2 + 6), ValueColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Text, Theme.Small, new Rectangle(0, Height / 2 + 6, Width, Height / 2 - 8), Theme.SubText, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top);
    }
}
