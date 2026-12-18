using System.Drawing.Drawing2D;
using Argos.Vision.Models;

namespace Argos.UI;

public enum CanvasTool { Select, Rectangle, Circle, Ellipse, Triangle, Polygon, BrushPaste, BrushBackground }

/// <summary>
/// Visor de imagen con zoom/pan y edición de ROIs.
///  - Rueda: zoom alrededor del cursor. Botón derecho/central: desplazar.
///  - Rectángulo / Círculo / Elipse: arrastrar. Triángulo: 3 clics. Polígono: clics, doble clic o Enter para cerrar.
///  - Seleccionar: clic sobre una ROI; arrastrar para moverla; arrastrar un vértice para deformarla;
///    flechas para mover 1 px (Shift: 10 px); Supr para borrar; Esc cancela el dibujo.
/// </summary>
public sealed class ImageCanvas : Control
{
    private Bitmap? _image;
    private Size _imageSize;          // propio: el Bitmap puede haberse liberado cuando llega el siguiente
    private float _zoom = 1f;
    private PointF _pan;              // pantalla = imagen * zoom + pan

    private enum DragMode { None, Pan, Create, Move, Vertex, Paint }
    private DragMode _drag;
    private Point _lastMouse;
    private PointF _dragStartImg;
    private PointF _mouseImg;
    private int _vertexIndex = -1;
    private readonly List<RoiPoint> _pending = new();

    public ImageCanvas()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.FromArgb(28, 28, 30);
    }

    /// <summary>Imagen mostrada. El control no la libera: la gestiona quien la asigna.</summary>
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Bitmap? Image
    {
        get => _image;
        set
        {
            var size = value?.Size ?? Size.Empty;
            bool sizeChanged = size != _imageSize;
            _image = value;
            _imageSize = size;
            if (sizeChanged) FitToWindow(); else Invalidate();
        }
    }

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IList<Roi>? Rois { get; set; }
    public Roi? SelectedRoi { get; private set; }
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowEditing { get; set; } = true;
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<Roi, Color>? RoiColor { get; set; }

    private CanvasTool _tool;
    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public CanvasTool Tool
    {
        get => _tool;
        set { _tool = value; _pending.Clear(); _drag = DragMode.None; Cursor = value == CanvasTool.Select ? Cursors.Default : Cursors.Cross; Invalidate(); }
    }

    public event EventHandler? SelectionChanged;
    /// <summary>El usuario terminó de dibujar una forma (coordenadas de imagen).</summary>
    public event Action<RoiShape, List<RoiPoint>>? ShapeDrawn;
    public event EventHandler? RoiModified;
    /// <summary>Terminó una edición completa (soltar el ratón tras mover, o flecha): punto de deshacer.</summary>
    public event EventHandler? EditCompleted;
    private bool _moved;

    [System.ComponentModel.Browsable(false), System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyText { get; set; } = "Abra una imagen para comenzar";

    /// <summary>El usuario intentó mover o borrar una zona bloqueada.</summary>
    public event EventHandler? LockedEditAttempted;
    /// <summary>Pincelada sobre la imagen (coordenadas y radio en px de imagen; true = pasta).</summary>
    public event Action<PointF, float, bool>? MarkPainted;
    public event EventHandler? MarksCompleted;
    /// <summary>Cambió el zoom o el desplazamiento (para sincronizar dos visores).</summary>
    public event EventHandler? ViewChanged;

    private const float BrushScreenRadius = 6f;
    private PointF _lastMark;
    private bool IsBrush => Tool is CanvasTool.BrushPaste or CanvasTool.BrushBackground;

    /// <summary>Copia el zoom y el punto central de otro visor con una imagen del mismo tamaño.</summary>
    public void CopyViewFrom(ImageCanvas other)
    {
        var c = other.ToImage(new Point(other.Width / 2, other.Height / 2));
        _zoom = other._zoom;
        _pan = new PointF(Width / 2f - c.X * _zoom, Height / 2f - c.Y * _zoom);
        Invalidate();
    }

    private void OnViewChanged() { Invalidate(); ViewChanged?.Invoke(this, EventArgs.Empty); }

    private void PaintMark(PointF ip)
    {
        _lastMark = ip;
        MarkPainted?.Invoke(ip, BrushScreenRadius / _zoom, Tool == CanvasTool.BrushPaste);
        Invalidate();
    }

    public void ZoomBy(float factor)
    {
        if (_image is null) return;
        var c = new Point(Width / 2, Height / 2);
        var before = ToImage(c);
        _zoom = Math.Clamp(_zoom * factor, 0.02f, 40f);
        _pan = new PointF(c.X - before.X * _zoom, c.Y - before.Y * _zoom);
        OnViewChanged();
    }
    public event EventHandler? DeleteRequested;
    public event Action<PointF>? MouseImageMove;

    public void Select(Roi? roi)
    {
        if (ReferenceEquals(SelectedRoi, roi)) return;
        SelectedRoi = roi;
        Invalidate();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FitToWindow()
    {
        if (_image is null || Width < 10 || Height < 10) { Invalidate(); return; }
        _zoom = Math.Min((Width - 20f) / _image.Width, (Height - 20f) / _image.Height);
        _pan = new PointF((Width - _image.Width * _zoom) / 2, (Height - _image.Height * _zoom) / 2);
        OnViewChanged();
    }

    private PointF ToImage(Point p) => new((p.X - _pan.X) / _zoom, (p.Y - _pan.Y) / _zoom);
    private PointF ToScreen(float x, float y) => new(x * _zoom + _pan.X, y * _zoom + _pan.Y);
    private PointF ToScreen(RoiPoint p) => ToScreen(p.X, p.Y);

    // ---------------- Dibujo ----------------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        if (_image is null)
        {
            TextRenderer.DrawText(g, EmptyText, Font, ClientRectangle, Color.Gray,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // Solo se dibuja la parte visible de la imagen: rápido incluso con imágenes de muchos MP.
        var visImg = RectangleF.Intersect(new RectangleF(ToImage(Point.Empty), new SizeF(Width / _zoom, Height / _zoom)),
            new RectangleF(0, 0, _image.Width, _image.Height));
        if (visImg.Width > 0 && visImg.Height > 0)
        {
            var src = Rectangle.FromLTRB((int)Math.Floor(visImg.Left), (int)Math.Floor(visImg.Top),
                (int)Math.Ceiling(visImg.Right), (int)Math.Ceiling(visImg.Bottom));
            var p0 = ToScreen(src.X, src.Y);
            var dst = new RectangleF(p0.X, p0.Y, src.Width * _zoom, src.Height * _zoom);
            g.InterpolationMode = _zoom >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(_image, dst, src, GraphicsUnit.Pixel);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        if (Rois is not null)
        {
            foreach (var roi in Rois)
                DrawRoi(g, roi, ReferenceEquals(roi, SelectedRoi));
        }
        if (IsBrush) DrawMarks(g);
        DrawPending(g);
    }

    private void DrawMarks(Graphics g)
    {
        using var paste = new SolidBrush(Color.FromArgb(150, 0, 200, 90));
        using var back = new SolidBrush(Color.FromArgb(150, 230, 60, 40));
        foreach (var m in SelectedRoi?.Segmentation?.Marks ?? Enumerable.Empty<PasteMark>())
        {
            var s = ToScreen(m.X, m.Y);
            float r = m.Radius * _zoom;
            g.FillEllipse(m.IsPaste ? paste : back, s.X - r, s.Y - r, 2 * r, 2 * r);
        }
        var c = ToScreen(_mouseImg.X, _mouseImg.Y);
        using var pen = new Pen(Tool == CanvasTool.BrushPaste ? Color.Lime : Color.OrangeRed, 2);
        g.DrawEllipse(pen, c.X - BrushScreenRadius, c.Y - BrushScreenRadius, 2 * BrushScreenRadius, 2 * BrushScreenRadius);
    }

    private void DrawRoi(Graphics g, Roi roi, bool selected)
    {
        if (roi.Points.Count < 2) return;
        var color = RoiColor?.Invoke(roi) ?? Color.Lime;
        if (!roi.Enabled) color = Color.Gray;
        using var pen = new Pen(color, selected ? 2.5f : 1.5f);
        if (roi.Type == RoiType.RegistrationArea) pen.DashStyle = DashStyle.Dash;
        using var path = BuildPath(roi.Shape, roi.Points);
        g.DrawPath(pen, path);
        if (selected)
        {
            using var fill = new SolidBrush(Color.FromArgb(40, color));
            g.FillPath(fill, path);
            if (!roi.Locked) foreach (var p in roi.Points) // sin tiradores si está bloqueada
            {
                var s = ToScreen(p);
                g.FillRectangle(Brushes.White, s.X - 4, s.Y - 4, 8, 8);
                g.DrawRectangle(Pens.Black, s.X - 4, s.Y - 4, 8, 8);
            }
        }
        var b = RoiGeometry.BoundsF(roi.Shape, roi.Points);
        var lp = ToScreen(b.X, b.Y);
        using var br = new SolidBrush(color);
        g.DrawString(roi.Name, Font, br, lp.X, lp.Y - Font.Height - 1);
    }

    private GraphicsPath BuildPath(RoiShape shape, IReadOnlyList<RoiPoint> pts)
    {
        var path = new GraphicsPath();
        var b = RoiGeometry.BoundsF(shape, pts);
        var tl = ToScreen(b.X, b.Y);
        var rect = new RectangleF(tl.X, tl.Y, b.Width * _zoom, b.Height * _zoom);
        switch (shape)
        {
            case RoiShape.Rectangle: path.AddRectangle(rect); break;
            case RoiShape.Circle:
            case RoiShape.Ellipse: path.AddEllipse(rect); break;
            default: path.AddPolygon(pts.Select(ToScreen).ToArray()); break;
        }
        return path;
    }

    private void DrawPending(Graphics g)
    {
        using var pen = new Pen(Color.Yellow, 1.5f) { DashStyle = DashStyle.Dash };
        if (_drag == DragMode.Create)
        {
            var shape = Tool switch { CanvasTool.Circle => RoiShape.Circle, CanvasTool.Ellipse => RoiShape.Ellipse, _ => RoiShape.Rectangle };
            var pts = new List<RoiPoint> { new(_dragStartImg.X, _dragStartImg.Y), new(_mouseImg.X, _mouseImg.Y) };
            using var path = BuildPath(shape, pts);
            g.DrawPath(pen, path);
        }
        else if (_pending.Count > 0)
        {
            var screen = _pending.Select(ToScreen).Append(ToScreen(_mouseImg.X, _mouseImg.Y)).ToArray();
            g.DrawLines(pen, screen);
            foreach (var p in _pending.Select(ToScreen)) g.FillEllipse(Brushes.Yellow, p.X - 3, p.Y - 3, 6, 6);
        }
    }

    // ---------------- Ratón y teclado ----------------

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_image is null) return;
        var before = ToImage(e.Location);
        float factor = e.Delta > 0 ? 1.25f : 0.8f;
        _zoom = Math.Clamp(_zoom * factor, 0.02f, 40f);
        _pan = new PointF(e.X - before.X * _zoom, e.Y - before.Y * _zoom);
        OnViewChanged();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (_image is null) return;
        _lastMouse = e.Location;
        var ip = ToImage(e.Location);
        if (e.Button is MouseButtons.Right or MouseButtons.Middle)
        {
            _drag = DragMode.Pan;
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (IsBrush && AllowEditing)
        {
            _drag = DragMode.Paint;
            PaintMark(ip);
            return;
        }
        if (!AllowEditing || Tool == CanvasTool.Select)
        {
            // ¿Vértice de la ROI seleccionada?
            if (AllowEditing && SelectedRoi is { Locked: false })
            {
                for (int i = 0; i < SelectedRoi.Points.Count; i++)
                {
                    var s = ToScreen(SelectedRoi.Points[i]);
                    if (Math.Abs(s.X - e.X) <= 6 && Math.Abs(s.Y - e.Y) <= 6)
                    {
                        _drag = DragMode.Vertex; _vertexIndex = i;
                        return;
                    }
                }
            }
            var hit = HitTest(ip);
            Select(hit);
            // Sobre una zona bloqueada, arrastrar mueve la vista en vez de la zona.
            _drag = hit is { Locked: false } && AllowEditing ? DragMode.Move : DragMode.Pan;
            _dragStartImg = ip;
            return;
        }

        switch (Tool)
        {
            case CanvasTool.Rectangle:
            case CanvasTool.Circle:
            case CanvasTool.Ellipse:
                _drag = DragMode.Create;
                _dragStartImg = _mouseImg = ip;
                break;
            case CanvasTool.Triangle:
                _pending.Add(new RoiPoint(ip.X, ip.Y));
                if (_pending.Count == 3) FinishPending(RoiShape.Triangle);
                break;
            case CanvasTool.Polygon:
                if (e.Clicks >= 2) { FinishPending(RoiShape.Polygon); break; }
                _pending.Add(new RoiPoint(ip.X, ip.Y));
                break;
        }
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_image is null) return;
        var ip = ToImage(e.Location);
        _mouseImg = ip;
        MouseImageMove?.Invoke(ip);
        switch (_drag)
        {
            case DragMode.Pan:
                _pan = new PointF(_pan.X + e.X - _lastMouse.X, _pan.Y + e.Y - _lastMouse.Y);
                OnViewChanged();
                break;
            case DragMode.Paint:
                float step = BrushScreenRadius / _zoom * 0.7f;
                if (Math.Abs(ip.X - _lastMark.X) + Math.Abs(ip.Y - _lastMark.Y) >= step) PaintMark(ip);
                break;
            case DragMode.Move when SelectedRoi is not null:
                if (ip == _dragStartImg) break;
                SelectedRoi.Translate(ip.X - _dragStartImg.X, ip.Y - _dragStartImg.Y);
                _dragStartImg = ip;
                _moved = true;
                RoiModified?.Invoke(this, EventArgs.Empty);
                break;
            case DragMode.Vertex when SelectedRoi is not null && _vertexIndex >= 0:
                SelectedRoi.Points[_vertexIndex] = new RoiPoint(ip.X, ip.Y);
                _moved = true;
                RoiModified?.Invoke(this, EventArgs.Empty);
                break;
        }
        _lastMouse = e.Location;
        if (_drag != DragMode.None || _pending.Count > 0 || IsBrush) Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_drag == DragMode.Create)
        {
            var shape = Tool switch { CanvasTool.Circle => RoiShape.Circle, CanvasTool.Ellipse => RoiShape.Ellipse, _ => RoiShape.Rectangle };
            var pts = new List<RoiPoint> { new(_dragStartImg.X, _dragStartImg.Y), new(_mouseImg.X, _mouseImg.Y) };
            _drag = DragMode.None;
            if (RoiGeometry.IsValid(shape, pts)) ShapeDrawn?.Invoke(shape, pts);
        }
        bool painted = _drag == DragMode.Paint;
        _drag = DragMode.None;
        if (painted) MarksCompleted?.Invoke(this, EventArgs.Empty);
        _vertexIndex = -1;
        if (_moved) { _moved = false; EditCompleted?.Invoke(this, EventArgs.Empty); }
        Invalidate();
    }

    private void FinishPending(RoiShape shape)
    {
        var pts = _pending.ToList();
        _pending.Clear();
        if (RoiGeometry.IsValid(shape, pts)) ShapeDrawn?.Invoke(shape, pts);
        Invalidate();
    }

    private Roi? HitTest(PointF ip)
    {
        if (Rois is null) return null;
        // Primero las inspeccionables más pequeñas (la zona de registro suele cubrirlo todo).
        return Rois.Where(r => r.Points.Count >= 2 && RoiGeometry.Contains(r.Shape, r.Points, ip.X, ip.Y))
            .OrderBy(r => r.Type == RoiType.RegistrationArea ? 1 : 0)
            .ThenBy(r => { var b = RoiGeometry.BoundsF(r.Shape, r.Points); return b.Width * b.Height; })
            .FirstOrDefault();
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Enter or Keys.Escape
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape:
                _pending.Clear(); _drag = DragMode.None; Invalidate();
                break;
            case Keys.Enter when Tool == CanvasTool.Polygon:
                FinishPending(RoiShape.Polygon);
                break;
            case Keys.Delete or Keys.Left or Keys.Right or Keys.Up or Keys.Down when AllowEditing && SelectedRoi is { Locked: true }:
                LockedEditAttempted?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;
            case Keys.Delete when AllowEditing && SelectedRoi is not null:
                DeleteRequested?.Invoke(this, EventArgs.Empty);
                break;
            case Keys.Left or Keys.Right or Keys.Up or Keys.Down when AllowEditing && SelectedRoi is not null:
                float nudge = e.Shift ? 10 : 1;
                SelectedRoi.Translate(e.KeyCode == Keys.Left ? -nudge : e.KeyCode == Keys.Right ? nudge : 0,
                    e.KeyCode == Keys.Up ? -nudge : e.KeyCode == Keys.Down ? nudge : 0);
                RoiModified?.Invoke(this, EventArgs.Empty);
                EditCompleted?.Invoke(this, EventArgs.Empty);
                Invalidate();
                e.Handled = true;
                break;
        }
        base.OnKeyDown(e);
    }
}
