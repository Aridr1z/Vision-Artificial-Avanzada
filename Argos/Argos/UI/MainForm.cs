using Argos.Vision.Imaging;
using Argos.Vision.Inspection;
using Argos.Vision.Models;
using Argos.Vision.Pipeline;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace Argos.UI;

/// <summary>
/// Ventana principal. Diseño:
///  - Centro: la imagen (lo más importante, ocupa casi toda la pantalla).
///  - Derecha: panel de trabajo. En "Configurar" es un asistente por pasos (staged disclosure, como los
///    "Application Steps" de los sistemas de visión comerciales); en "Inspeccionar" muestra el veredicto,
///    contadores y acciones.
///  - Arriba: modo (Configurar / Inspeccionar) y receta. Abajo: barra de estado.
/// Opciones técnicas ocultas tras "Opciones avanzadas" (progressive disclosure, máx. 2 niveles).
/// </summary>
public sealed partial class MainForm : Form
{
    // ---------------- Estado de la receta ----------------
    private Recipe _recipe = new();
    private string? _recipePath;
    private Mat? _goldenMat;
    private Bitmap? _goldenBitmap;
    private Bitmap? _teachBitmap;
    private Bitmap? _inspectBitmap;
    private GoldenModel? _model;
    private bool _modelDirty = true;
    private bool _recipeDirty;
    private bool _inspectMode;

    // ---------------- Deshacer / rehacer ----------------
    private readonly Stack<Recipe> _undo = new();
    private readonly Stack<Recipe> _redo = new();
    private Recipe _committed = new();

    // ---------------- Estructura ----------------
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000, InitialDelay = 400 };
    private readonly ChoiceButton _modeSetup = new("⚙  Configurar");
    private readonly ChoiceButton _modeInspect = new("▶  Inspeccionar");
    private readonly Label _recipeLabel = new() { AutoSize = true, Font = Theme.Base, ForeColor = Theme.SubText };
    private readonly Panel _right = new() { Dock = DockStyle.Right, BackColor = Theme.Window };
    private readonly FlowLayoutPanel _setupFlow = NewScrollFlow();
    private readonly FlowLayoutPanel _inspectFlow = NewScrollFlow();
    private readonly Panel _setupView = new() { Dock = DockStyle.Fill };
    private readonly Panel _inspectView = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Label _hint = new() { Dock = DockStyle.Top, AutoSize = false, Font = Theme.Base, ForeColor = Theme.Accent, BackColor = Theme.AccentLight, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ImageCanvas _canvas = new() { Dock = DockStyle.Fill, EmptyText = "Paso 1: abre la foto de una placa buena (golden) desde el panel derecho →" };
    private readonly ImageCanvas _viewCanvas = new() { Dock = DockStyle.Fill, AllowEditing = false, EmptyText = "Revisa una imagen o una carpeta desde el panel derecho →" };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _coords = new() { AutoSize = true };

    private int PanelWidth => LogicalToDeviceUnits(420);
    private int StepWidth => PanelWidth - LogicalToDeviceUnits(40) - SystemInformation.VerticalScrollBarWidth;
    private int S(int v) => LogicalToDeviceUnits(v);

    public MainForm()
    {
        Text = "Argos – Inspección visual";
        Font = Theme.Base;
        BackColor = Theme.Window;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new System.Drawing.Size(S(1440), S(900));
        MinimumSize = new System.Drawing.Size(S(1000), S(650));
        KeyPreview = true;
        _canvas.BackColor = _viewCanvas.BackColor = Theme.CanvasBack;

        BuildShell();
        BuildSetupPanel();
        BuildInspectPanel();
        WireCommon();
        NewRecipe();
        SetMode(false);
    }

    // =====================================================================
    // Armazón
    // =====================================================================

    private static FlowLayoutPanel NewScrollFlow() => new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        BackColor = Theme.Window
    };

    private void BuildShell()
    {
        // --- Cabecera ---
        var header = new Panel { Dock = DockStyle.Top, Height = S(52), BackColor = Theme.Surface };
        header.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1); };
        var left = new FlowLayoutPanel { Dock = DockStyle.Left, AutoSize = true, WrapContents = false, Padding = new Padding(S(14), S(12), 0, 0), BackColor = Theme.Surface };
        left.Controls.Add(new Label { Text = "ARGOS", AutoSize = true, Font = Theme.Header, ForeColor = Theme.Accent, Margin = new Padding(0, 0, S(6), 0) });
        left.Controls.Add(new Label { Text = "Inspección visual", AutoSize = true, Font = Theme.Header, ForeColor = Theme.Text, Margin = new Padding(0, 0, S(24), 0) });
        foreach (var b in new[] { _modeSetup, _modeInspect })
        {
            b.Size = new System.Drawing.Size(S(140), S(30));
            b.Margin = new Padding(0, S(-2), 0, 0);
            left.Controls.Add(b);
        }
        _modeSetup.Click += (_, _) => SetMode(false);
        _modeInspect.Click += (_, _) => SetMode(true);
        _tips.SetToolTip(_modeSetup, "Preparar la receta: placa golden y zonas a revisar.");
        _tips.SetToolTip(_modeInspect, "Revisar placas con la receta actual.");

        var rightHdr = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, S(11), S(12), 0), BackColor = Theme.Surface };
        var save = new FlatButton("Guardar receta") { Size = new System.Drawing.Size(S(120), S(30)) };
        save.Click += (_, _) => SaveRecipe(false);
        var open = new FlatButton("Abrir receta…") { Size = new System.Drawing.Size(S(110), S(30)) };
        open.Click += (_, _) => OpenRecipe();
        _tips.SetToolTip(save, "Guardar (Ctrl+S)");
        _tips.SetToolTip(open, "Abrir una receta guardada (Ctrl+O)");
        _recipeLabel.Margin = new Padding(0, S(7), S(12), 0);
        rightHdr.Controls.AddRange(new Control[] { save, open, _recipeLabel });
        header.Controls.Add(left);
        header.Controls.Add(rightHdr);

        // --- Panel derecho ---
        _right.Width = PanelWidth;
        _right.Padding = new Padding(S(10), S(10), S(4), S(4));
        _right.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawLine(p, 0, 0, 0, _right.Height); };
        _right.Controls.Add(_inspectFlow);
        _right.Controls.Add(_setupFlow);

        // --- Vista de configuración ---
        _hint.Height = S(34);
        _hint.Padding = new Padding(S(12), 0, S(8), 0);
        _setupView.Controls.Add(_canvas);
        _setupView.Controls.Add(BuildZoomBar(_canvas));
        _setupView.Controls.Add(_hint);

        // --- Vista de inspección ---
        BuildInspectView();

        var center = new Panel { Dock = DockStyle.Fill };
        center.Controls.Add(_setupView);
        center.Controls.Add(_inspectView);

        var statusStrip = new StatusStrip { BackColor = Theme.Surface, SizingGrip = false };
        statusStrip.Items.Add(_status);
        statusStrip.Items.Add(_coords);

        Controls.Add(center);
        Controls.Add(_right);
        Controls.Add(header);
        Controls.Add(statusStrip);
    }

    private Control BuildZoomBar(ImageCanvas canvas)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = S(36), BackColor = Theme.Surface, Padding = new Padding(S(6), S(3), 0, 0), WrapContents = false };
        FlatButton Mk(string t, string tip, Action a)
        {
            var b = new FlatButton(t) { Size = new System.Drawing.Size(S(t.Length > 2 ? 110 : 34), S(28)) };
            b.Click += (_, _) => a();
            _tips.SetToolTip(b, tip);
            return b;
        }
        bar.Controls.Add(Mk("−", "Alejar (rueda del ratón)", () => canvas.ZoomBy(0.8f)));
        bar.Controls.Add(Mk("+", "Acercar (rueda del ratón)", () => canvas.ZoomBy(1.25f)));
        bar.Controls.Add(Mk("Ver todo", "Ajustar la imagen a la ventana", canvas.FitToWindow));
        bar.Controls.Add(new Label
        {
            AutoSize = true, ForeColor = Theme.SubText, Font = Theme.Small, Margin = new Padding(S(10), S(7), 0, 0),
            Text = "Rueda: zoom  ·  Botón derecho: mover la vista  ·  Ctrl+Z: deshacer"
        });
        return bar;
    }

    private void WireCommon()
    {
        _canvas.MouseImageMove += p => _coords.Text = $"x={p.X:0}  y={p.Y:0}";
        _viewCanvas.MouseImageMove += p => _coords.Text = $"x={p.X:0}  y={p.Y:0}";
        KeyDown += OnFormKeyDown;
        FormClosing += (_, e) =>
        {
            if (_batchCts is not null)
            {
                Info("Hay una inspección de carpeta en curso. Pulsa «Detener» antes de salir.");
                e.Cancel = true;
                return;
            }
            if (!ConfirmDiscard()) e.Cancel = true;
        };
    }

    private void OnFormKeyDown(object? sender, KeyEventArgs e)
    {
        bool inText = ActiveControl is TextBoxBase || ActiveControl is PropertyGrid || ActiveControl?.Parent is PropertyGrid;
        if (e.Control && e.KeyCode == Keys.S) { SaveRecipe(false); e.Handled = true; }
        else if (e.Control && e.KeyCode == Keys.O) { OpenRecipe(); e.Handled = true; }
        else if (!inText && !_inspectMode && e.Control && e.KeyCode == Keys.Z) { Undo(); e.Handled = true; }
        else if (!inText && !_inspectMode && e.Control && e.KeyCode == Keys.Y) { Redo(); e.Handled = true; }
        else if (_inspectMode && e.KeyCode == Keys.F5 && _batchCts is null) { _ = InspectSingleAsync(); e.Handled = true; }
    }

    /// <summary>Cambia entre configurar e inspeccionar. Para inspeccionar la receta debe estar lista.</summary>
    private void SetMode(bool inspect)
    {
        if (inspect && EnsureModel(showErrors: true) is null) inspect = false;
        _inspectMode = inspect;
        _modeSetup.Checked = !inspect;
        _modeInspect.Checked = inspect;
        _setupFlow.Visible = _setupView.Visible = !inspect;
        _inspectFlow.Visible = _inspectView.Visible = inspect;
        if (inspect) SetStatus("Modo inspección. F5: revisar una imagen.");
        else RefreshSteps();
    }

    // =====================================================================
    // Receta y golden
    // =====================================================================

    private void NewRecipe()
    {
        _recipe = new Recipe();
        _recipePath = null;
        SetGolden(null);
        _recipeDirty = false;
        BindRecipe();
    }

    private void BindRecipe()
    {
        _canvas.Rois = _recipe.Rois;
        _canvas.Select(null);
        _modelDirty = true;
        _recipeDirty = false;
        ResetHistory();
        RefreshAll();
    }

    private void OpenGolden()
    {
        using var dlg = new OpenFileDialog { Filter = ImageFilter(), Title = "Elige la foto de una placa buena (golden)" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var mat = ImageIO.Read(dlg.FileName);
            if (_goldenMat is not null && _recipe.Rois.Count > 0 && _goldenMat.Size() != mat.Size())
                Info("La nueva imagen tiene otro tamaño que la anterior. Revisa que las zonas sigan en su sitio.");
            SetGolden(mat);
            _recipe.GoldenImagePath = dlg.FileName;
            if (_recipe.Name == "Nueva receta") _recipe.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
            Commit();
            ExpandStep(1);
            SetStatus($"Imagen golden cargada ({mat.Width}×{mat.Height} px).");
        }
        catch (Exception ex) { Error("No se pudo abrir la imagen. ¿Es un archivo de imagen válido?", ex); }
    }

    private void SetGolden(Mat? mat)
    {
        _goldenMat?.Dispose();
        _goldenMat = mat;
        var old = _goldenBitmap;
        _goldenBitmap = mat?.ToBitmap();
        _teachBitmap?.Dispose();
        _teachBitmap = null;
        if (_showDetected is not null) _showDetected.Checked = false;
        _canvas.Image = _goldenBitmap;
        old?.Dispose();
        _modelDirty = true;
    }

    private void OpenRecipe()
    {
        if (_batchCts is not null || !ConfirmDiscard()) return;
        using var dlg = new OpenFileDialog { Filter = "Receta Argos (*.json)|*.json", Title = "Abrir receta" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        LoadRecipe(dlg.FileName);
    }

    /// <summary>Abre una receta (también desde la línea de comandos: Argos.exe receta.json [--inspeccion]).</summary>
    public void LoadRecipe(string path, bool startInspecting = false)
    {
        try
        {
            var recipe = Recipe.Load(path);
            Mat? golden = null;
            if (File.Exists(recipe.GoldenImagePath)) golden = ImageIO.Read(recipe.GoldenImagePath);
            else Info($"No se encontró la imagen golden de esta receta:\n{recipe.GoldenImagePath}\n\nÁbrela de nuevo en el paso 1.");
            _recipe = recipe;
            _recipePath = path;
            SetGolden(golden);
            BindRecipe();
            SetMode(startInspecting && golden is not null);
            if (!_inspectMode) ExpandStep(golden is null ? 0 : 2);
            SetStatus($"Receta «{recipe.Name}» abierta: {recipe.Rois.Count} zonas.");
        }
        catch (Exception ex) { Error("No se pudo abrir la receta.", ex); }
    }

    private bool SaveRecipe(bool saveAs)
    {
        if (_batchCts is not null) return false;
        if (saveAs || _recipePath is null)
        {
            using var dlg = new SaveFileDialog { Filter = "Receta Argos (*.json)|*.json", FileName = SafeName(_recipe.Name) + ".json", Title = "Guardar receta" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            _recipePath = dlg.FileName;
            _recipe.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
        }
        try
        {
            _recipe.Save(_recipePath);
            _recipeDirty = false;
            RefreshAll();
            SetStatus("Receta guardada en " + _recipePath);
            return true;
        }
        catch (Exception ex) { Error("No se pudo guardar la receta.", ex); return false; }
    }

    private bool ConfirmDiscard()
    {
        if (!_recipeDirty) return true;
        var r = MessageBox.Show(this, "La receta tiene cambios sin guardar.\n¿Quieres guardarlos?", "Argos",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return r == DialogResult.No || (r == DialogResult.Yes && SaveRecipe(false));
    }

    /// <summary>Construye (si hace falta) el modelo golden a partir de la receta actual.</summary>
    private GoldenModel? EnsureModel(bool showErrors)
    {
        string? problem = null;
        if (_goldenMat is null) problem = "Primero abre la imagen golden (paso 1).";
        else if (!_recipe.Rois.Any(r => r.IsInspectable)) problem = "Primero crea al menos una zona a revisar (paso 3).";
        else if (_recipe.Rois.GroupBy(r => r.Name).FirstOrDefault(g => g.Count() > 1) is { } dup)
            problem = $"Hay dos zonas con el mismo nombre («{dup.Key}»). Cambia uno de los nombres.";
        if (problem is not null)
        {
            if (showErrors) Info(problem);
            return null;
        }
        if (_model is not null && !_modelDirty) return _model;
        try
        {
            Cursor = Cursors.WaitCursor;
            var model = GoldenModel.Build(_recipe, _goldenMat!, InspectorFactory.CreateDefault());
            _model?.Dispose();
            _model = model;
            _modelDirty = false;
            _teachBitmap?.Dispose();
            using (var teach = OverlayRenderer.DrawTeach(model)) _teachBitmap = teach.ToBitmap();
            return model;
        }
        catch (Exception ex)
        {
            if (showErrors) Error("No se pudo preparar la receta.", ex);
            return null;
        }
        finally { Cursor = Cursors.Default; }
    }

    // =====================================================================
    // Deshacer / rehacer (cada edición completa es un punto de deshacer)
    // =====================================================================

    private void ResetHistory()
    {
        _undo.Clear();
        _redo.Clear();
        _committed = _recipe.Clone();
    }

    /// <summary>Registra el estado actual como un cambio (deshacible).</summary>
    private void Commit()
    {
        _undo.Push(_committed);
        _committed = _recipe.Clone();
        _redo.Clear();
        _modelDirty = true;
        _recipeDirty = true;
        RefreshAll();
    }

    private void Undo()
    {
        if (_undo.Count == 0) { SetStatus("No hay nada que deshacer."); return; }
        _redo.Push(_recipe.Clone());
        Restore(_undo.Pop());
        SetStatus("Cambio deshecho.");
    }

    private void Redo()
    {
        if (_redo.Count == 0) { SetStatus("No hay nada que rehacer."); return; }
        _undo.Push(_recipe.Clone());
        Restore(_redo.Pop());
        SetStatus("Cambio rehecho.");
    }

    private void Restore(Recipe snapshot)
    {
        string? selected = _canvas.SelectedRoi?.Name;
        string goldenPath = _recipe.GoldenImagePath; // deshacer afecta a las zonas y ajustes, no a la imagen cargada
        _recipe = snapshot.Clone();
        _recipe.GoldenImagePath = goldenPath;
        _committed = _recipe.Clone();
        _canvas.Rois = _recipe.Rois;
        _canvas.Select(_recipe.Rois.FirstOrDefault(r => r.Name == selected));
        _modelDirty = true;
        _recipeDirty = true;
        RefreshAll();
    }

    private void RefreshAll()
    {
        _recipeLabel.Text = $"Receta: {_recipe.Name}{(_recipeDirty ? "  (sin guardar)" : "")}";
        Text = $"Argos – {_recipe.Name}{(_recipeDirty ? " *" : "")}";
        RefreshZoneList();
        UpdateZoneCard();
        RefreshSteps();
        _canvas.Invalidate();
    }

    // =====================================================================
    // Utilidades
    // =====================================================================

    private static string ImageFilter() =>
        "Imágenes|" + string.Join(";", ImageIO.SupportedExtensions.Select(e => "*" + e)) + "|Todos los archivos|*.*";

    private static string SafeName(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void SetStatus(string text) => _status.Text = text;
    private void SetHint(string text) => _hint.Text = "💡  " + text;

    private void Info(string text) => MessageBox.Show(this, text, "Argos", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void Error(string text, Exception ex) =>
        MessageBox.Show(this, text + "\n\nDetalle técnico: " + ex.Message, "Argos", MessageBoxButtons.OK, MessageBoxIcon.Error);

    private Label Para(string text, int width, Font? font = null, Color? color = null) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new System.Drawing.Size(width, 0), Font = font ?? Theme.Base,
        ForeColor = color ?? Theme.SubText, Margin = new Padding(0, S(2), 0, S(6))
    };

    private FlatButton Btn(string text, int width, FlatButton.Kind kind, Action onClick, string? tip = null)
    {
        var b = new FlatButton(text, kind) { Size = new System.Drawing.Size(width, S(34)) };
        b.Click += (_, _) => onClick();
        if (tip is not null) _tips.SetToolTip(b, tip);
        return b;
    }

    /// <summary>Enlace "Opciones avanzadas ▸" que muestra/oculta un control (2.º nivel de divulgación).</summary>
    private LinkLabel AdvancedToggle(string text, Control target)
    {
        var link = new LinkLabel { Text = text + "  ▸", AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover, Margin = new Padding(0, S(6), 0, S(4)) };
        target.Visible = false;
        link.LinkClicked += (_, _) =>
        {
            target.Visible = !target.Visible;
            link.Text = text + (target.Visible ? "  ▾" : "  ▸");
        };
        return link;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _model?.Dispose(); _goldenMat?.Dispose();
            _goldenBitmap?.Dispose(); _teachBitmap?.Dispose(); _inspectBitmap?.Dispose();
            _drainTimer.Dispose(); _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
