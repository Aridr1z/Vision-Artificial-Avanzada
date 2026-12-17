using System.Collections.Concurrent;
using System.Text;
using Argos.Vision.Imaging;
using Argos.Vision.Inspection;
using Argos.Vision.Models;
using Argos.Vision.Pipeline;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace Argos.UI;

/// <summary>Ventana principal: edición de receta (golden + ROIs) e inspección (individual y por lote).</summary>
public sealed class MainForm : Form
{
    // --- Estado ---
    private Recipe _recipe = new();
    private string? _recipePath;
    private Mat? _goldenMat;
    private Bitmap? _goldenBitmap;
    private Bitmap? _teachBitmap;
    private Bitmap? _inspectBitmap;
    private GoldenModel? _model;
    private bool _modelDirty = true;
    private bool _recipeDirty;
    private CancellationTokenSource? _batchCts;
    private ConcurrentQueue<InspectionResult>? _liveResults;
    private readonly List<InspectionResult> _results = new();
    private int _viewRequest;
    private string _outputFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Argos");

    // --- Controles ---
    private readonly ImageCanvas _canvas = new() { Dock = DockStyle.Fill };
    private readonly ImageCanvas _viewCanvas = new() { Dock = DockStyle.Fill, AllowEditing = false };
    private readonly ListBox _roiList = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly PropertyGrid _props = new() { Dock = DockStyle.Fill, ToolbarVisible = false, PropertySort = PropertySort.Categorized };
    private readonly ToolStripComboBox _typeCombo = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private readonly ToolStripButton _teachToggle = new("Ver máscaras") { CheckOnClick = true };
    private readonly Dictionary<CanvasTool, ToolStripButton> _toolButtons = new();
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly DataGridView _grid = new();
    private readonly TextBox _details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, Font = new Font("Consolas", 9f), WordWrap = false };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill };
    private readonly Label _batchStatus = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly NumericUpDown _workers = new() { Minimum = 1, Maximum = Environment.ProcessorCount, Value = Math.Max(1, Environment.ProcessorCount - 1), Width = 50 };
    private readonly CheckBox _saveNg = new() { Text = "Guardar imágenes NG", Checked = true, AutoSize = true };
    private readonly Label _outLabel = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
    private readonly Button _btnSingle = new() { Text = "Inspeccionar imagen…", AutoSize = true };
    private readonly Button _btnBatchFiles = new() { Text = "Lote: archivos…", AutoSize = true };
    private readonly Button _btnBatchFolder = new() { Text = "Lote: carpeta…", AutoSize = true };
    private readonly Button _btnCancel = new() { Text = "Cancelar", AutoSize = true, Enabled = false };
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _coords = new() { AutoSize = true };
    private readonly System.Windows.Forms.Timer _drainTimer = new() { Interval = 250 };
    private ToolStrip _toolStrip = null!;

    public MainForm()
    {
        Text = "Argos – Inspección visual de placas";
        Width = 1400; Height = 900;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        BuildLayout();
        WireEvents();
        NewRecipe();
    }

    // =====================================================================
    // Construcción de la interfaz
    // =====================================================================

    private void BuildLayout()
    {
        _toolStrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, ImageScalingSize = new System.Drawing.Size(16, 16) };
        _toolStrip.Items.Add(new ToolStripButton("Nueva receta", null, (_, _) => { if (ConfirmDiscard()) NewRecipe(); }));
        _toolStrip.Items.Add(new ToolStripButton("Abrir golden…", null, (_, _) => OpenGolden()));
        _toolStrip.Items.Add(new ToolStripButton("Abrir receta…", null, (_, _) => OpenRecipe()));
        _toolStrip.Items.Add(new ToolStripButton("Guardar", null, (_, _) => SaveRecipe(false)));
        _toolStrip.Items.Add(new ToolStripButton("Guardar como…", null, (_, _) => SaveRecipe(true)));
        _toolStrip.Items.Add(new ToolStripSeparator());

        foreach (var (tool, label) in new[]
                 {
                     (CanvasTool.Select, "Seleccionar"), (CanvasTool.Rectangle, "▭ Rectángulo"), (CanvasTool.Circle, "◯ Círculo"),
                     (CanvasTool.Ellipse, "⬭ Elipse"), (CanvasTool.Triangle, "△ Triángulo"), (CanvasTool.Polygon, "⬠ Polígono")
                 })
        {
            var b = new ToolStripButton(label) { Tag = tool };
            b.Click += (_, _) => SetTool(tool);
            _toolButtons[tool] = b;
            _toolStrip.Items.Add(b);
        }
        _toolStrip.Items.Add(new ToolStripSeparator());
        _toolStrip.Items.Add(new ToolStripLabel("Tipo de ROI nueva:"));
        foreach (var t in Enum.GetValues<RoiType>()) _typeCombo.Items.Add(t);
        _typeCombo.SelectedItem = RoiType.PasteLine;
        _toolStrip.Items.Add(_typeCombo);
        _toolStrip.Items.Add(new ToolStripSeparator());
        _toolStrip.Items.Add(new ToolStripButton("Enseñar / probar golden", null, (_, _) => TeachGolden()));
        _toolStrip.Items.Add(_teachToggle);
        _toolStrip.Items.Add(new ToolStripButton("Ajustar vista", null, (_, _) => { _canvas.FitToWindow(); _viewCanvas.FitToWindow(); }));

        // --- Pestaña receta ---
        var recipeTab = new TabPage("1. Receta (golden + ROIs)");
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_canvas);
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4, ColumnCount = 1 };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 65));
        right.Controls.Add(new Label { Text = "ROIs", Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        right.Controls.Add(_roiList, 0, 1);
        var roiButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        roiButtons.Controls.Add(MakeButton("Eliminar", (_, _) => DeleteSelectedRoi()));
        roiButtons.Controls.Add(MakeButton("Duplicar", (_, _) => DuplicateSelectedRoi()));
        roiButtons.Controls.Add(MakeButton("Ajustes de receta", (_, _) => { _canvas.Select(null); _props.SelectedObject = _recipe; }));
        right.Controls.Add(roiButtons, 0, 2);
        right.Controls.Add(_props, 0, 3);
        split.Panel2.Controls.Add(right);
        recipeTab.Controls.Add(split);
        split.HandleCreated += (_, _) => { split.SplitterDistance = Math.Max(100, split.Width - 380); };

        // --- Pestaña inspección ---
        var inspectTab = new TabPage("2. Inspección");
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        top.Controls.AddRange(new Control[]
        {
            _btnSingle, _btnBatchFiles, _btnBatchFolder, _btnCancel,
            new Label { Text = "Hilos:", AutoSize = true, Padding = new Padding(10, 6, 0, 0) }, _workers,
            _saveNg, MakeButton("Carpeta de salida…", (_, _) => ChooseOutputFolder()), _outLabel
        });
        var progressRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 26, ColumnCount = 2 };
        progressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        progressRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        progressRow.Controls.Add(_progress, 0, 0);
        progressRow.Controls.Add(_batchStatus, 1, 0);

        ConfigureGrid();
        var inspSplit = new SplitContainer { Dock = DockStyle.Fill };
        inspSplit.Panel1.Controls.Add(_grid);
        var viewSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        viewSplit.Panel1.Controls.Add(_viewCanvas);
        viewSplit.Panel2.Controls.Add(_details);
        inspSplit.Panel2.Controls.Add(viewSplit);
        inspSplit.HandleCreated += (_, _) => inspSplit.SplitterDistance = Math.Max(200, inspSplit.Width * 2 / 5);
        viewSplit.HandleCreated += (_, _) => viewSplit.SplitterDistance = Math.Max(100, viewSplit.Height * 3 / 4);
        inspectTab.Controls.Add(inspSplit);
        inspectTab.Controls.Add(progressRow);
        inspectTab.Controls.Add(top);

        _tabs.TabPages.Add(recipeTab);
        _tabs.TabPages.Add(inspectTab);

        var statusStrip = new StatusStrip();
        statusStrip.Items.Add(_status);
        statusStrip.Items.Add(_coords);

        Controls.Add(_tabs);
        Controls.Add(_toolStrip);
        Controls.Add(statusStrip);
        UpdateOutputLabel();
        SetTool(CanvasTool.Select);
    }

    private static Button MakeButton(string text, EventHandler onClick)
    {
        var b = new Button { Text = text, AutoSize = true };
        b.Click += onClick;
        return b;
    }

    private void ConfigureGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.VirtualMode = true;           // 5000 filas sin coste: las celdas se piden bajo demanda
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        void Col(string name, int width) => _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });
        Col("#", 50); Col("Archivo", 200); Col("Resultado", 70); Col("dx", 55); Col("dy", 55); Col("Ángulo", 60);
        Col("ms", 55); Col("Motivo", 400);
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _results.Count) return;
            var r = _results[e.RowIndex];
            e.Value = e.ColumnIndex switch
            {
                0 => e.RowIndex + 1,
                1 => r.FileName,
                2 => r.Status switch { InspectionStatus.Pass => "PASS", InspectionStatus.Fail => "FAIL", _ => "ERROR" },
                3 => r.Registration.Dx.ToString("0.0"),
                4 => r.Registration.Dy.ToString("0.0"),
                5 => r.Registration.AngleDeg.ToString("0.00"),
                6 => r.ElapsedMs.ToString("0"),
                7 => r.Status == InspectionStatus.Pass ? "" : r.Summary,
                _ => null
            };
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex != 2 || e.RowIndex >= _results.Count || e.CellStyle is null) return;
            e.CellStyle.BackColor = _results[e.RowIndex].Status == InspectionStatus.Pass ? Color.FromArgb(200, 240, 200) : Color.FromArgb(250, 200, 200);
        };
        _grid.SelectionChanged += async (_, _) =>
        {
            if (_grid.CurrentRow is { } row && row.Index < _results.Count) await ShowResultAsync(_results[row.Index]);
        };
    }

    private void WireEvents()
    {
        _canvas.ShapeDrawn += OnShapeDrawn;
        _canvas.SelectionChanged += (_, _) =>
        {
            _roiList.SelectedItem = _canvas.SelectedRoi;
            _props.SelectedObject = _canvas.SelectedRoi ?? (object)_recipe;
        };
        _canvas.RoiModified += (_, _) => { MarkDirty(); _props.Refresh(); };
        _canvas.DeleteRequested += (_, _) => DeleteSelectedRoi();
        _canvas.MouseImageMove += p => _coords.Text = $"x={p.X:0} y={p.Y:0}";
        _canvas.RoiColor = RoiColorFor;
        _viewCanvas.MouseImageMove += p => _coords.Text = $"x={p.X:0} y={p.Y:0}";

        _roiList.SelectedIndexChanged += (_, _) =>
        {
            if (_roiList.SelectedItem is Roi r && !ReferenceEquals(r, _canvas.SelectedRoi)) _canvas.Select(r);
        };
        _props.PropertyValueChanged += (_, _) =>
        {
            MarkDirty();
            RefreshRoiList();
            _canvas.Invalidate();
        };
        _teachToggle.CheckedChanged += (_, _) => UpdateCanvasImage();

        _btnSingle.Click += async (_, _) => await InspectSingleAsync();
        _btnBatchFiles.Click += async (_, _) => await BatchFromFilesAsync();
        _btnBatchFolder.Click += async (_, _) => await BatchFromFolderAsync();
        _btnCancel.Click += (_, _) => _batchCts?.Cancel();
        _drainTimer.Tick += (_, _) => DrainResults();

        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.S) { SaveRecipe(false); e.Handled = true; }
        };
        FormClosing += (_, e) =>
        {
            if (_batchCts is not null) { MessageBox.Show(this, "Hay un lote en curso. Cancélelo antes de salir."); e.Cancel = true; return; }
            if (!ConfirmDiscard()) e.Cancel = true;
        };
    }

    private static Color RoiColorFor(Roi r) => r.Type switch
    {
        RoiType.PasteLine => Color.Magenta,
        RoiType.PasteDot => Color.Orange,
        RoiType.Screw => Color.DeepSkyBlue,
        RoiType.Component => Color.Cyan,
        RoiType.Anomaly => Color.Red,
        RoiType.Color => Color.LightGreen,
        _ => Color.Yellow
    };

    // =====================================================================
    // Receta y golden
    // =====================================================================

    private void NewRecipe()
    {
        _recipe = new Recipe();
        _recipePath = null;
        SetGolden(null, "");
        _recipeDirty = false;
        BindRecipe();
    }

    private void BindRecipe()
    {
        _canvas.Rois = _recipe.Rois;
        _canvas.Select(null);
        RefreshRoiList();
        _props.SelectedObject = _recipe;
        MarkDirty();
        _recipeDirty = false;
        UpdateTitle();
    }

    private void OpenGolden()
    {
        using var dlg = new OpenFileDialog { Filter = ImageFilter(), Title = "Seleccionar imagen golden" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var mat = ImageIO.Read(dlg.FileName);
            if (_goldenMat is not null && _recipe.Rois.Count > 0 && _goldenMat.Size() != mat.Size())
                MessageBox.Show(this, "La nueva golden tiene otro tamaño: revise la posición de las ROIs.", "Aviso");
            SetGolden(mat, dlg.FileName);
            _recipe.GoldenImagePath = dlg.FileName;
            if (_recipe.Name == "Nueva receta") _recipe.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
            MarkDirty();
            _props.Refresh();
            SetStatus($"Golden cargada: {mat.Width}×{mat.Height}. Dibuje las ROIs con las herramientas de forma.");
        }
        catch (Exception ex) { ShowError("No se pudo abrir la imagen", ex); }
    }

    private void SetGolden(Mat? mat, string path)
    {
        _goldenMat?.Dispose();
        _goldenMat = mat;
        var oldBmp = _goldenBitmap;
        _goldenBitmap = mat is null ? null : mat.ToBitmap();
        _teachBitmap?.Dispose(); _teachBitmap = null;
        _teachToggle.Checked = false;
        _canvas.Image = _goldenBitmap;
        oldBmp?.Dispose();
    }

    private void OpenRecipe()
    {
        if (!ConfirmDiscard()) return;
        using var dlg = new OpenFileDialog { Filter = "Receta Argos (*.json)|*.json", Title = "Abrir receta" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var recipe = Recipe.Load(dlg.FileName);
            Mat? golden = null;
            if (File.Exists(recipe.GoldenImagePath)) golden = ImageIO.Read(recipe.GoldenImagePath);
            else MessageBox.Show(this, $"No se encontró la golden:\n{recipe.GoldenImagePath}\nÁbrala con 'Abrir golden…'.", "Aviso");
            _recipe = recipe;
            _recipePath = dlg.FileName;
            SetGolden(golden, recipe.GoldenImagePath);
            BindRecipe();
            SetStatus($"Receta cargada: {recipe.Rois.Count} ROIs.");
        }
        catch (Exception ex) { ShowError("No se pudo abrir la receta", ex); }
    }

    private bool SaveRecipe(bool saveAs)
    {
        if (saveAs || _recipePath is null)
        {
            using var dlg = new SaveFileDialog { Filter = "Receta Argos (*.json)|*.json", FileName = _recipe.Name + ".json" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return false;
            _recipePath = dlg.FileName;
        }
        try
        {
            _recipe.Save(_recipePath);
            _recipeDirty = false;
            UpdateTitle();
            SetStatus("Receta guardada: " + _recipePath);
            return true;
        }
        catch (Exception ex) { ShowError("No se pudo guardar", ex); return false; }
    }

    private bool ConfirmDiscard()
    {
        if (!_recipeDirty) return true;
        var r = MessageBox.Show(this, "La receta tiene cambios sin guardar. ¿Guardarlos?", "Argos",
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return r == DialogResult.No || (r == DialogResult.Yes && SaveRecipe(false));
    }

    // =====================================================================
    // ROIs
    // =====================================================================

    private void SetTool(CanvasTool tool)
    {
        _canvas.Tool = tool;
        foreach (var (t, b) in _toolButtons) b.Checked = t == tool;
        SetStatus(tool switch
        {
            CanvasTool.Select => "Seleccionar: clic en una ROI, arrastrar para mover, vértices para deformar, Supr para borrar.",
            CanvasTool.Triangle => "Triángulo: haga 3 clics.",
            CanvasTool.Polygon => "Polígono: clic en cada vértice; doble clic o Enter para cerrar; Esc cancela.",
            _ => "Arrastre sobre la imagen para dibujar."
        });
    }

    private void OnShapeDrawn(RoiShape shape, List<RoiPoint> pts)
    {
        if (_goldenMat is null) { SetStatus("Primero abra una imagen golden."); return; }
        var type = _typeCombo.SelectedItem is RoiType t ? t : RoiType.PasteLine;
        var roi = new Roi { Shape = shape, Type = type, Name = NextName(type) };
        roi.Points.AddRange(pts);
        _recipe.Rois.Add(roi);
        RefreshRoiList();
        _canvas.Select(roi);
        MarkDirty();
    }

    private string NextName(RoiType type)
    {
        string prefix = type switch
        {
            RoiType.PasteLine => "Linea", RoiType.PasteDot => "Punto", RoiType.Screw => "Tornillo",
            RoiType.Component => "Comp", RoiType.Anomaly => "Difer", RoiType.Color => "Color", _ => "Registro"
        };
        int i = 1;
        while (_recipe.Rois.Any(r => r.Name == $"{prefix}_{i}")) i++;
        return $"{prefix}_{i}";
    }

    private void DeleteSelectedRoi()
    {
        if (_canvas.SelectedRoi is not { } roi) return;
        _recipe.Rois.Remove(roi);
        _canvas.Select(null);
        RefreshRoiList();
        MarkDirty();
    }

    private void DuplicateSelectedRoi()
    {
        if (_canvas.SelectedRoi is not { } roi) return;
        var copy = new Roi { Shape = roi.Shape, Type = roi.Type, Name = NextName(roi.Type), Enabled = roi.Enabled };
        var tmp = new Recipe { Rois = { roi } }.Clone(); // copia profunda de parámetros vía JSON
        copy.Params = tmp.Rois[0].Params;
        copy.Points.AddRange(roi.Points);
        copy.Translate(20, 20);
        _recipe.Rois.Add(copy);
        RefreshRoiList();
        _canvas.Select(copy);
        MarkDirty();
    }

    private void RefreshRoiList()
    {
        var sel = _canvas.SelectedRoi;
        _roiList.BeginUpdate();
        _roiList.Items.Clear();
        foreach (var r in _recipe.Rois) _roiList.Items.Add(r);
        _roiList.SelectedItem = sel;
        _roiList.EndUpdate();
    }

    private void MarkDirty()
    {
        _modelDirty = true;
        _recipeDirty = true;
        UpdateTitle();
    }

    private void UpdateTitle() =>
        Text = $"Argos – {_recipe.Name}{(_recipeDirty ? " *" : "")}{(_recipePath is null ? "" : "  [" + _recipePath + "]")}";

    // =====================================================================
    // Enseñanza
    // =====================================================================

    /// <summary>Construye (si hace falta) el modelo golden a partir de la receta actual.</summary>
    private GoldenModel? EnsureModel()
    {
        if (_goldenMat is null) { MessageBox.Show(this, "Abra primero una imagen golden."); return null; }
        if (!_recipe.Rois.Any(r => r.IsInspectable)) { MessageBox.Show(this, "Defina al menos una ROI de inspección."); return null; }
        var dup = _recipe.Rois.GroupBy(r => r.Name).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) { MessageBox.Show(this, $"Hay ROIs con el nombre repetido '{dup.Key}'."); return null; }
        if (_model is not null && !_modelDirty) return _model;
        try
        {
            Cursor = Cursors.WaitCursor;
            var model = GoldenModel.Build(_recipe, _goldenMat, InspectorFactory.CreateDefault());
            _model?.Dispose();
            _model = model;
            _modelDirty = false;
            _teachBitmap?.Dispose();
            using (var teach = OverlayRenderer.DrawTeach(model)) _teachBitmap = teach.ToBitmap();
            UpdateCanvasImage();
            return model;
        }
        catch (Exception ex) { ShowError("Error al enseñar la golden", ex); return null; }
        finally { Cursor = Cursors.Default; }
    }

    private void TeachGolden()
    {
        var model = EnsureModel();
        if (model is null) return;
        _teachToggle.Checked = true;
        var sb = new StringBuilder();
        sb.AppendLine($"Golden enseñada: {model.KeyPoints.Length} puntos característicos para el registro, {model.Rois.Count} ROIs.");
        sb.AppendLine(model.Warnings.Count == 0 ? "Sin advertencias." : "Advertencias:\n- " + string.Join("\n- ", model.Warnings));
        sb.AppendLine("\nEn la vista 'Ver máscaras', la pasta detectada se pinta en magenta y el eje de las líneas en amarillo.");
        MessageBox.Show(this, sb.ToString(), "Enseñanza", MessageBoxButtons.OK,
            model.Warnings.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void UpdateCanvasImage()
    {
        if (_teachToggle.Checked && (_teachBitmap is null || _modelDirty)) { EnsureModel(); }
        _canvas.Image = _teachToggle.Checked && _teachBitmap is not null ? _teachBitmap : _goldenBitmap;
    }

    // =====================================================================
    // Inspección
    // =====================================================================

    private async Task InspectSingleAsync()
    {
        var model = EnsureModel();
        if (model is null) return;
        using var dlg = new OpenFileDialog { Filter = ImageFilter(), Title = "Imagen a inspeccionar", Multiselect = false };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _tabs.SelectedIndex = 1;
        SetBusy(true);
        try
        {
            var engine = new InspectionEngine(model);
            var (result, bmp) = await Task.Run(() =>
            {
                using var img = ImageIO.Read(dlg.FileName);
                using var output = engine.Inspect(img, dlg.FileName, OverlayMode.Full);
                return (output.Result, output.Overlay?.ToBitmap());
            });
            _results.Add(result);
            _grid.RowCount = _results.Count;
            ShowBitmap(bmp);
            ShowDetails(result);
            SetStatus($"{result.FileName}: {result.Status} en {result.ElapsedMs:0} ms");
        }
        catch (Exception ex) { ShowError("Error de inspección", ex); }
        finally { SetBusy(false); }
    }

    private async Task BatchFromFilesAsync()
    {
        using var dlg = new OpenFileDialog { Filter = ImageFilter(), Title = "Imágenes a inspeccionar", Multiselect = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        await RunBatchAsync(dlg.FileNames);
    }

    private async Task BatchFromFolderAsync()
    {
        using var dlg = new FolderBrowserDialog { Description = "Carpeta con imágenes a inspeccionar" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var files = Directory.EnumerateFiles(dlg.SelectedPath, "*.*", SearchOption.AllDirectories)
            .Where(ImageIO.IsImageFile).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) { MessageBox.Show(this, "La carpeta no contiene imágenes."); return; }
        await RunBatchAsync(files);
    }

    private async Task RunBatchAsync(IReadOnlyList<string> files)
    {
        var model = EnsureModel();
        if (model is null) return;
        _tabs.SelectedIndex = 1;
        _results.Clear();
        _grid.RowCount = 0;
        _progress.Maximum = files.Count;
        _progress.Value = 0;

        var engine = new InspectionEngine(model);
        var options = new BatchOptions
        {
            Workers = (int)_workers.Value,
            OutputFolder = Path.Combine(_outputFolder, SafeName(_recipe.Name)),
            SaveFailImages = _saveNg.Checked
        };
        var batch = new BatchProcessor(engine, options);
        _liveResults = batch.Results;
        _batchCts = new CancellationTokenSource();
        SetBusy(true);
        _drainTimer.Start();
        var progress = new Progress<BatchProgress>(p =>
        {
            _progress.Value = Math.Min(_progress.Maximum, p.Processed);
            _batchStatus.Text = $"{p.Processed}/{p.Total}  PASS {p.Passed}  FAIL {p.Failed}  ERROR {p.Errors}  ·  {p.ImagesPerSecond:0.0} img/s  ·  {p.Elapsed:mm\\:ss}";
        });
        try
        {
            var summary = await batch.RunAsync(files, progress, _batchCts.Token);
            DrainResults();
            var sb = new StringBuilder();
            sb.AppendLine(summary.Cancelled ? "Lote cancelado." : "Lote terminado.");
            sb.AppendLine($"Procesadas: {summary.Passed + summary.Failed + summary.Errors} de {summary.Total}");
            sb.AppendLine($"PASS: {summary.Passed}   FAIL: {summary.Failed}   ERROR: {summary.Errors}");
            sb.AppendLine($"Tiempo: {summary.Elapsed:hh\\:mm\\:ss}  ({summary.ImagesPerSecond:0.0} img/s, {options.Workers} hilos)");
            if (summary.FailuresByRoi.Count > 0)
                sb.AppendLine("Fallos por ROI: " + string.Join(", ", summary.FailuresByRoi.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}")));
            if (summary.CsvPath is not null) sb.AppendLine($"\nResultados: {summary.CsvPath}");
            _batchStatus.Text = sb.ToString().Split('\n')[2];
            MessageBox.Show(this, sb.ToString(), "Lote", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { ShowError("Error en el lote", ex); }
        finally
        {
            _drainTimer.Stop();
            _batchCts.Dispose();
            _batchCts = null;
            _liveResults = null;
            SetBusy(false);
        }
    }

    /// <summary>Pasa a la tabla los resultados que el lote va dejando en la cola concurrente.</summary>
    private void DrainResults()
    {
        if (_liveResults is null) return;
        int before = _results.Count;
        while (_liveResults.TryDequeue(out var r)) _results.Add(r);
        if (_results.Count != before) _grid.RowCount = _results.Count;
    }

    private async Task ShowResultAsync(InspectionResult result)
    {
        ShowDetails(result);
        if (_batchCts is not null || _model is null || _modelDirty) return; // no re-inspeccionar durante el lote
        int request = Interlocked.Increment(ref _viewRequest);
        var engine = new InspectionEngine(_model);
        try
        {
            var bmp = await Task.Run(() =>
            {
                if (!File.Exists(result.FilePath)) return null;
                using var img = ImageIO.Read(result.FilePath);
                using var output = engine.Inspect(img, result.FilePath, OverlayMode.Full);
                return output.Overlay?.ToBitmap();
            });
            if (request == _viewRequest) ShowBitmap(bmp); else bmp?.Dispose();
        }
        catch (Exception ex) { SetStatus("No se pudo mostrar: " + ex.Message); }
    }

    private void ShowBitmap(Bitmap? bmp)
    {
        var old = _inspectBitmap;
        _inspectBitmap = bmp;
        _viewCanvas.Image = bmp;
        old?.Dispose();
    }

    private void ShowDetails(InspectionResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{r.FileName}  →  {r.Status}   ({r.ElapsedMs:0} ms)");
        var reg = r.Registration;
        sb.AppendLine(reg.Success
            ? $"Registro: {reg.Method}  dx={reg.Dx:0.0}px dy={reg.Dy:0.0}px  ángulo={reg.AngleDeg:0.000}°  escala={reg.Scale:0.0000}  inliers={reg.Inliers}  calidad={reg.Quality:0.00}"
            : $"Registro FALLIDO: {reg.Message}");
        var ph = r.Photometric;
        sb.AppendLine($"Histograma: media {ph.TestMean:0.0} (golden {ph.GoldenMean:0.0}), desv {ph.TestStd:0.0} (golden {ph.GoldenStd:0.0}), saturados {ph.SaturatedPercent:0.0}%, no-uniformidad {ph.NonUniformity:P0}");
        sb.AppendLine($"Correcciones: {ph}");
        if (r.Error is not null) sb.AppendLine("ERROR: " + r.Error);
        sb.AppendLine();
        foreach (var roi in r.Rois)
        {
            sb.AppendLine($"[{(roi.Pass ? "PASS" : "FAIL")}] {roi.RoiName} ({roi.Type}): {roi.Message}");
            sb.AppendLine("        " + string.Join("  ", roi.Metrics.Select(kv => $"{kv.Key}={kv.Value}")));
        }
        _details.Text = sb.ToString().Replace("\n", Environment.NewLine).Replace("\r\r", "\r");
    }

    private void SetBusy(bool busy)
    {
        _btnSingle.Enabled = _btnBatchFiles.Enabled = _btnBatchFolder.Enabled = !busy;
        _btnCancel.Enabled = busy && _batchCts is not null;
        _toolStrip.Enabled = !busy;
        _tabs.TabPages[0].Enabled = !busy;
        _workers.Enabled = _saveNg.Enabled = !busy;
        Cursor = busy && _batchCts is null ? Cursors.WaitCursor : Cursors.Default;
    }

    private void ChooseOutputFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Carpeta donde guardar CSV e imágenes NG", SelectedPath = _outputFolder };
        if (dlg.ShowDialog(this) == DialogResult.OK) { _outputFolder = dlg.SelectedPath; UpdateOutputLabel(); }
    }

    private void UpdateOutputLabel() => _outLabel.Text = "Salida: " + _outputFolder;

    // =====================================================================
    // Utilidades
    // =====================================================================

    private static string ImageFilter() =>
        "Imágenes|" + string.Join(";", ImageIO.SupportedExtensions.Select(e => "*" + e)) + "|Todos|*.*";

    private static string SafeName(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void SetStatus(string text) => _status.Text = text;

    private void ShowError(string title, Exception ex) =>
        MessageBox.Show(this, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _model?.Dispose(); _goldenMat?.Dispose();
            _goldenBitmap?.Dispose(); _teachBitmap?.Dispose(); _inspectBitmap?.Dispose();
            _drainTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
