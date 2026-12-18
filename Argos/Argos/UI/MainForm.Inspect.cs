using System.Collections.Concurrent;
using System.Diagnostics;
using Argos.Vision.Imaging;
using Argos.Vision.Models;
using Argos.Vision.Pipeline;
using OpenCvSharp.Extensions;

namespace Argos.UI;

/// <summary>Modo "Inspeccionar": veredicto grande, contadores, acciones y detalle legible.</summary>
public sealed partial class MainForm
{
    private CancellationTokenSource? _batchCts;
    private ConcurrentQueue<InspectionResult>? _liveResults;
    private readonly List<InspectionResult> _results = new();
    private readonly List<int> _viewIdx = new();
    private bool _onlyFails;
    private int _viewRequest;
    /// <summary>
    /// Guardado de resultados (informe CSV y fotos de defectos). Desactivado por ahora: la revisión no escribe nada en
    /// disco y sus opciones no se muestran. Poner en true para recuperarlo.
    /// </summary>
    private static readonly bool SaveResultsEnabled = false;
    private string _outputFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Argos");
    private readonly System.Windows.Forms.Timer _drainTimer = new() { Interval = 250 };

    private Panel _verdict = null!;
    private Label _verdictText = null!;
    private Label _verdictSub = null!;
    private StatCard _statTotal = null!, _statOk = null!, _statNg = null!, _statYield = null!;
    private FlatButton _btnOne = null!, _btnFolder = null!, _btnFiles = null!, _btnStop = null!;
    private ProgressBar _progress = null!;
    private Label _progressText = null!;
    private ListView _zoneResults = null!;
    private CheckBox _saveNg = null!;
    private NumericUpDown _workers = null!;
    private Label _outLabel = null!;
    private Label _lastCsv = null!;
    private readonly DataGridView _grid = new();
    private Label _gridTitle = null!;
    private readonly ImageCanvas _goldenCanvas = new() { Dock = DockStyle.Fill, AllowEditing = false, BackColor = Theme.CanvasBack, EmptyText = "Sin golden" };
    private ChoiceButton _btnMarks = null!, _btnCompare = null!;
    private TableLayoutPanel _compareTable = null!;
    private Control _goldenSide = null!;
    private Label _viewTitle = null!;
    private Bitmap? _inspectClean;   // alineada, sin marcas
    private bool _syncingViews;
    private InspectionResult? _shownResult; // a qué resultado corresponde la imagen en pantalla

    private void BuildInspectPanel()
    {
        int W = StepWidth;
        var f = _inspectFlow;
        f.Padding = new Padding(0, 0, 0, S(10));

        // --- Veredicto (estado = color + icono + texto) ---
        _verdict = new Panel { Width = W, Height = S(116), BackColor = Theme.Surface, Margin = new Padding(0, 0, 0, S(8)) };
        _verdict.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawRectangle(p, 0, 0, _verdict.Width - 1, _verdict.Height - 1); };
        _verdictText = new Label { Dock = DockStyle.Fill, Font = Theme.Verdict, TextAlign = ContentAlignment.MiddleCenter, Text = "—", ForeColor = Theme.Disabled };
        _verdictSub = new Label { Dock = DockStyle.Bottom, Height = S(30), Font = Theme.Base, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.SubText, Text = "Aún no se ha revisado ninguna placa", AutoEllipsis = true };
        _verdict.Controls.Add(_verdictText);
        _verdict.Controls.Add(_verdictSub);
        f.Controls.Add(_verdict);

        // --- Contadores ---
        var stats = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        int sw = (W - S(18)) / 4;
        _statTotal = new StatCard("Revisadas", Theme.Text) { Size = new System.Drawing.Size(sw, S(62)) };
        _statOk = new StatCard("OK", Theme.Pass) { Size = new System.Drawing.Size(sw, S(62)) };
        _statNg = new StatCard("Con defecto", Theme.Fail) { Size = new System.Drawing.Size(sw, S(62)) };
        _statYield = new StatCard("% OK", Theme.Text) { Size = new System.Drawing.Size(sw, S(62)), Margin = new Padding(0, 0, 0, S(6)) };
        stats.Controls.AddRange(new Control[] { _statTotal, _statOk, _statNg, _statYield });
        f.Controls.Add(stats);

        // --- Acciones ---
        f.Controls.Add(Section("Revisar placas", W));
        _btnOne = Btn("▶  Revisar una imagen…   (F5)", W, FlatButton.Kind.Primary, () => _ = InspectSingleAsync(), "Elige una foto y verás el resultado al instante.");
        _btnOne.Height = S(42);
        _btnFolder = Btn("Revisar una carpeta completa…", W, FlatButton.Kind.Secondary, () => _ = BatchFromFolderAsync(), "Revisa todas las imágenes de una carpeta (incluye subcarpetas).");
        _btnFiles = Btn("Elegir varias imágenes…", W, FlatButton.Kind.Secondary, () => _ = BatchFromFilesAsync());
        _btnStop = Btn("■  Detener", W, FlatButton.Kind.Danger, () => _batchCts?.Cancel(), "Detiene la revisión en curso. Lo ya revisado se conserva.");
        _btnStop.Enabled = false;
        f.Controls.AddRange(new Control[] { _btnOne, _btnFolder, _btnFiles, _btnStop });
        _progress = new ProgressBar { Width = W, Height = S(14), Margin = new Padding(0, S(6), 0, S(2)) };
        _progressText = Para("", W, Theme.Small);
        f.Controls.Add(_progress);
        f.Controls.Add(_progressText);

        // --- Detalle ---
        f.Controls.Add(Section("Qué se revisó en esta placa", W));
        _zoneResults = new ListView
        {
            Width = W, Height = S(210), View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.FixedSingle, ShowItemToolTips = true
        };
        _zoneResults.Columns.Add("", S(34));
        _zoneResults.Columns.Add("Zona", (int)(W * 0.30));
        _zoneResults.Columns.Add("Resultado", (int)(W * 0.58));
        f.Controls.Add(_zoneResults);

        // --- Opciones (2.º nivel) ---
        var opts = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        _saveNg = new CheckBox { Text = "Guardar una foto marcada de cada placa con defecto", AutoSize = true, Checked = true, MaximumSize = new System.Drawing.Size(W, 0) };
        if (SaveResultsEnabled) opts.Controls.Add(_saveNg);
        if (SaveResultsEnabled) opts.Controls.Add(Btn("Carpeta de resultados…", W, FlatButton.Kind.Secondary, ChooseOutputFolder));
        _outLabel = Para("", W, Theme.Small);
        if (SaveResultsEnabled) opts.Controls.Add(_outLabel);
        var wRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        wRow.Controls.Add(new Label { Text = "Hilos del procesador a usar:", AutoSize = true, Margin = new Padding(0, S(4), S(6), 0) });
        _workers = new NumericUpDown { Minimum = 1, Maximum = Environment.ProcessorCount, Value = Environment.ProcessorCount, Width = S(60) };
        wRow.Controls.Add(_workers);
        opts.Controls.Add(wRow);
        opts.Controls.Add(Para("Por defecto usa todos. Trabajan con prioridad baja para que la computadora siga respondiendo.", W, Theme.Small));
        f.Controls.Add(AdvancedToggle("Opciones", opts));
        f.Controls.Add(opts);

        if (SaveResultsEnabled) f.Controls.Add(Btn("Abrir carpeta de resultados", W, FlatButton.Kind.Secondary, OpenOutputFolder));
        _lastCsv = Para("", W, Theme.Small);
        if (SaveResultsEnabled) f.Controls.Add(_lastCsv);

        _drainTimer.Tick += (_, _) => DrainResults();
        UpdateOutputLabel();
        UpdateStats();
    }

    private Label Section(string text, int width) => new()
    {
        Text = text, AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text, Margin = new Padding(0, S(12), 0, S(4)), MaximumSize = new System.Drawing.Size(width, 0)
    };

    /// <summary>Centro en modo inspección: imagen resultado arriba, historial abajo.</summary>
    private void BuildInspectView()
    {
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BackColor = Theme.Border, SplitterWidth = 4, FixedPanel = FixedPanel.Panel2 };
        var top = new Panel { Dock = DockStyle.Fill };
        top.Controls.Add(BuildCompareArea());
        top.Controls.Add(BuildZoomBar(_viewCanvas));
        top.Controls.Add(BuildViewBar());
        split.Panel1.Controls.Add(top);

        var bottom = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(38), Padding = new Padding(S(8), S(5), 0, 0), WrapContents = false, BackColor = Theme.Surface };
        _gridTitle = new Label { Text = "Historial", AutoSize = true, Font = Theme.Title, Margin = new Padding(0, S(3), S(16), 0) };
        bar.Controls.Add(_gridTitle);
        var all = new ChoiceButton("Todas") { Size = new System.Drawing.Size(S(90), S(28)), Checked = true };
        var fails = new ChoiceButton("Solo con defecto") { Size = new System.Drawing.Size(S(140), S(28)) };
        all.Click += (_, _) => { all.Checked = true; fails.Checked = false; SetFilter(false); };
        fails.Click += (_, _) => { all.Checked = false; fails.Checked = true; SetFilter(true); };
        bar.Controls.Add(all);
        bar.Controls.Add(fails);
        var clear = new FlatButton("Limpiar historial") { Size = new System.Drawing.Size(S(130), S(28)), Margin = new Padding(S(16), S(2), 0, 0) };
        clear.Click += (_, _) => { if (!_busy) ClearResults(); };
        bar.Controls.Add(clear);
        ConfigureGrid();
        bottom.Controls.Add(_grid);
        bottom.Controls.Add(bar);
        split.Panel2.Controls.Add(bottom);
        _inspectView.Controls.Add(split);
        // El historial ocupa una altura fija abajo; al redimensionar crece la imagen.
        bool sized = false;
        split.SizeChanged += (_, _) =>
        {
            if (sized || split.Height < S(450)) return;
            sized = true;
            split.SplitterDistance = split.Height - S(230);
        };
    }

    /// <summary>Barra "cómo ver la imagen": con o sin marcas, y al lado de la golden.</summary>
    private Control BuildViewBar()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(38), Padding = new Padding(S(8), S(3), 0, 0), WrapContents = false, BackColor = Theme.Surface };
        bar.Controls.Add(new Label { Text = "Ver:", AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, S(6), S(8), 0) });
        _btnMarks = new ChoiceButton("Contornos y marcas") { Size = new System.Drawing.Size(S(160), S(28)), Checked = true };
        _btnMarks.Click += (_, _) => ToggleMarks();
        _tips.SetToolTip(_btnMarks, "Muestra u oculta los contornos para ver la foto limpia (tecla M).");
        _btnCompare = new ChoiceButton("Comparar con la golden") { Size = new System.Drawing.Size(S(180), S(28)) };
        _btnCompare.Click += (_, _) => ToggleCompare();
        _tips.SetToolTip(_btnCompare, "Pone la golden al lado; el zoom y el movimiento van sincronizados (tecla C).");
        bar.Controls.Add(_btnMarks);
        bar.Controls.Add(_btnCompare);
        return bar;
    }

    private Control BuildCompareArea()
    {
        Label Title(string text) => new() { Text = text, Dock = DockStyle.Top, Height = S(24), Font = Theme.Bold, ForeColor = Theme.Text, BackColor = Theme.Window, TextAlign = ContentAlignment.MiddleCenter };
        _goldenSide = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(3), 0), Visible = false };
        _goldenSide.Controls.Add(_goldenCanvas);
        _goldenSide.Controls.Add(Title("GOLDEN (referencia)"));
        var right = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _viewTitle = Title("IMAGEN ANALIZADA");
        _viewTitle.Visible = false;
        right.Controls.Add(_viewCanvas);
        right.Controls.Add(_viewTitle);
        _compareTable = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Border };
        _compareTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        _compareTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _compareTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _compareTable.Controls.Add(_goldenSide, 0, 0);
        _compareTable.Controls.Add(right, 1, 0);
        _viewCanvas.ViewChanged += (_, _) => SyncViews(_viewCanvas, _goldenCanvas);
        _goldenCanvas.ViewChanged += (_, _) => SyncViews(_goldenCanvas, _viewCanvas);
        _goldenCanvas.MouseImageMove += p => _coords.Text = $"x={p.X:0}  y={p.Y:0}";
        return _compareTable;
    }

    private void SyncViews(ImageCanvas from, ImageCanvas to)
    {
        // La imagen analizada se muestra alineada a la golden: el mismo punto tiene las mismas coordenadas.
        if (_syncingViews || !_btnCompare.Checked || from.Image is null || to.Image is null) return;
        _syncingViews = true;
        try { to.CopyViewFrom(from); }
        finally { _syncingViews = false; }
    }

    private void ToggleMarks()
    {
        _btnMarks.Checked = !_btnMarks.Checked;
        ApplyInspectImage();
    }

    private void ToggleCompare()
    {
        bool on = !_btnCompare.Checked;
        _btnCompare.Checked = on;
        _compareTable.SuspendLayout();
        _goldenSide.Visible = _viewTitle.Visible = on;
        _compareTable.ColumnStyles[0] = on ? new ColumnStyle(SizeType.Percent, 50) : new ColumnStyle(SizeType.Absolute, 0);
        _compareTable.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, on ? 50 : 100);
        _compareTable.ResumeLayout(true);
        if (_viewCanvas.Image is not null) _viewCanvas.FitToWindow(); else _goldenCanvas.FitToWindow();
    }

    private void ApplyInspectImage() =>
        _viewCanvas.Image = _btnMarks.Checked ? _inspectBitmap : _inspectClean ?? _inspectBitmap;

    private void ClearResults()
    {
        _shownResult = null;
        _viewRequest++; // descarta la imagen que aún se esté preparando
        _results.Clear();
        SetFilter(_onlyFails);
        UpdateStats();
        ShowVerdict(null);
        ShowBitmap(null, null);
        _progress.Value = 0;
        _progressText.Text = "";
    }

    private void ConfigureGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.VirtualMode = true;   // miles de filas sin coste: las celdas se piden bajo demanda
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = _grid.AllowUserToDeleteRows = _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.BackgroundColor = Theme.Surface;
        _grid.BorderStyle = BorderStyle.None;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.GridColor = Theme.Border;
        _grid.EnableHeadersVisualStyles = false;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Window;
        _grid.ColumnHeadersDefaultCellStyle.Font = Theme.Bold;
        _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.AccentLight;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        _grid.RowTemplate.Height = S(26);
        void Col(string name, int width, bool fill = false) => _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = name, Width = S(width), SortMode = DataGridViewColumnSortMode.NotSortable,
            AutoSizeMode = fill ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
        });
        Col("#", 55); Col("Imagen", 220); Col("Resultado", 120); Col("Motivo", 300, fill: true); Col("Tiempo", 70);
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _viewIdx.Count) return;
            int idx = _viewIdx[e.RowIndex];
            var r = _results[idx];
            e.Value = e.ColumnIndex switch
            {
                0 => idx + 1,
                1 => r.FileName,
                2 => StatusText(r.Status),
                3 => r.Status == InspectionStatus.Pass ? "" : FriendlySummary(r),
                4 => $"{r.ElapsedMs:0} ms",
                _ => null
            };
        };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex != 2 || e.RowIndex >= _viewIdx.Count || e.CellStyle is null) return;
            var st = _results[_viewIdx[e.RowIndex]].Status;
            e.CellStyle.ForeColor = st == InspectionStatus.Pass ? Theme.Pass : Theme.Fail;
            e.CellStyle.Font = Theme.Bold;
        };
        // SelectionChanged puede llegar cuando CurrentRow aún es la fila anterior: se lee después, ya asentado.
        _grid.SelectionChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(ShowCurrentRow); };
    }

    private async void ShowCurrentRow()
    {
        if (_grid.CurrentRow is not { } row || row.Index >= _viewIdx.Count) return;
        var result = _results[_viewIdx[row.Index]];
        if (!ReferenceEquals(result, _shownResult)) await ShowResultAsync(result);
    }

    private static string StatusText(InspectionStatus s) => s switch
    {
        InspectionStatus.Pass => "✔  OK",
        InspectionStatus.Fail => "✖  DEFECTO",
        _ => "⚠  ERROR"
    };

    private static string FriendlySummary(InspectionResult r)
    {
        if (r.Status == InspectionStatus.Error) return "No se pudo revisar: " + (r.Error ?? "error");
        if (!r.Registration.Success) return "No se pudo alinear la placa (¿placa distinta, muy movida o imagen borrosa?)";
        return string.Join("  ·  ", r.FailedRois.Select(z => $"{z.RoiName}: {z.Message}"));
    }

    // =====================================================================
    // Acciones
    // =====================================================================

    private async Task InspectSingleAsync()
    {
        var model = EnsureModel(showErrors: true);
        if (model is null || _busy) return;
        using var dlg = new OpenFileDialog { Filter = ImageFilter(), Title = "Elige la imagen de la placa a revisar" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        SetBusy(true, batch: false);
        using var lease = UseModel();
        try
        {
            var engine = new InspectionEngine(model);
            _viewRequest++;
            var (result, bmp, clean) = await Task.Run(() =>
            {
                using var img = ImageIO.Read(dlg.FileName);
                using var output = engine.Inspect(img, dlg.FileName, OverlayMode.Full);
                return (output.Result, output.Overlay?.ToBitmap(), output.Aligned?.ToBitmap());
            });
            _shownResult = result;
            AddResult(result);
            if (_viewIdx.Count > 0 && ReferenceEquals(_results[_viewIdx[^1]], result))
                _grid.CurrentCell = _grid.Rows[_viewIdx.Count - 1].Cells[0]; // la fila marcada es la que se ve
            ShowBitmap(bmp, clean);
            ShowVerdict(result);
            SetStatus($"{result.FileName}: {StatusText(result.Status)} en {result.ElapsedMs:0} ms");
        }
        catch (Exception ex) { Error("No se pudo revisar la imagen.", ex); }
        finally { SetBusy(false, batch: false); }
    }

    private async Task BatchFromFilesAsync()
    {
        using var dlg = new OpenFileDialog { Filter = ImageFilter(), Title = "Elige las imágenes a revisar", Multiselect = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        await RunBatchAsync(dlg.FileNames);
    }

    private async Task BatchFromFolderAsync()
    {
        using var dlg = new FolderBrowserDialog { Description = "Elige la carpeta con las imágenes a revisar", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var files = Directory.EnumerateFiles(dlg.SelectedPath, "*.*", SearchOption.AllDirectories)
            .Where(ImageIO.IsImageFile).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        if (files.Length == 0) { Info("Esa carpeta no tiene imágenes (png, jpg, bmp, tif)."); return; }
        await RunBatchAsync(files);
    }

    private async Task RunBatchAsync(IReadOnlyList<string> files)
    {
        var model = EnsureModel(showErrors: true);
        if (model is null || _busy) return;
        if (_results.Count > 0 && MessageBox.Show(this, $"Se van a revisar {files.Count} imágenes.\nEl historial actual se limpiará. ¿Continuar?",
                "Argos", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

        ClearResults();
        _progress.Maximum = files.Count;
        _progress.Value = 0;

        var options = new BatchOptions
        {
            Workers = (int)_workers.Value,
            OutputFolder = SaveResultsEnabled ? Path.Combine(_outputFolder, SafeName(_recipe.Name)) : null, // null = no escribe nada
            SaveFailImages = SaveResultsEnabled && _saveNg.Checked
        };
        var batch = new BatchProcessor(new InspectionEngine(model), options);
        _liveResults = batch.Results;
        _batchCts = new CancellationTokenSource();
        SetBusy(true, batch: true);
        using var lease = UseModel();
        _drainTimer.Start();
        var progress = new Progress<BatchProgress>(p =>
        {
            _progress.Value = Math.Min(_progress.Maximum, p.Processed);
            var left = p.ImagesPerSecond > 0 ? TimeSpan.FromSeconds((p.Total - p.Processed) / p.ImagesPerSecond) : TimeSpan.Zero;
            _progressText.Text = $"{p.Processed} de {p.Total}  ·  {p.ImagesPerSecond:0.0} imágenes/s  ·  quedan ≈ {left:mm\\:ss}";
        });
        try
        {
            var summary = await batch.RunAsync(files, progress, _batchCts.Token);
            DrainResults();
            int done = summary.Passed + summary.Failed + summary.Errors;
            _progressText.Text = $"{(summary.Cancelled ? "Detenido" : "Terminado")}: {done} de {summary.Total} en {summary.Elapsed:hh\\:mm\\:ss} ({summary.ImagesPerSecond:0.0} imágenes/s)";
            _lastCsv.Text = summary.CsvPath is null ? "" : "Informe: " + summary.CsvPath;
            var top = summary.FailuresByRoi.OrderByDescending(k => k.Value).Take(3).Select(k => $"{k.Key} ({k.Value})");
            var msg = $"{(summary.Cancelled ? "Revisión detenida." : "Revisión terminada.")}\n\n" +
                      $"✔ OK: {summary.Passed}\n✖ Con defecto: {summary.Failed}\n⚠ Con error: {summary.Errors}\n\n" +
                      (summary.FailuresByRoi.Count > 0 ? $"Zonas que más fallan: {string.Join(", ", top)}\n\n" : "") +
                      (SaveResultsEnabled ? "Los resultados se guardaron en la carpeta de resultados." : "Elige una fila del historial para ver cada placa.");
            MessageBox.Show(this, msg, "Argos", MessageBoxButtons.OK, summary.Failed + summary.Errors > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (Exception ex) { Error("La revisión de la carpeta se interrumpió.", ex); }
        finally
        {
            _drainTimer.Stop();
            _batchCts.Dispose();
            _batchCts = null;
            _liveResults = null;
            SetBusy(false, batch: true);
            SetStatus("Elige una fila del historial para ver la imagen.");
            ShowCurrentRow(); // la fila que quedó marcada se ve sin tener que volver a elegirla
        }
    }

    /// <summary>Pasa a la tabla los resultados que el lote deja en la cola concurrente.</summary>
    private void DrainResults()
    {
        if (_liveResults is null) return;
        InspectionResult? last = null;
        while (_liveResults.TryDequeue(out var r)) { AddResult(r, refresh: false); last = r; }
        if (last is null) return;
        _grid.RowCount = _viewIdx.Count;
        UpdateStats();
        ShowVerdict(last);
    }

    private void AddResult(InspectionResult r, bool refresh = true)
    {
        _results.Add(r);
        if (!_onlyFails || r.Status != InspectionStatus.Pass) _viewIdx.Add(_results.Count - 1);
        if (!refresh) return;
        _grid.RowCount = _viewIdx.Count;
        UpdateStats();
    }

    private void SetFilter(bool onlyFails)
    {
        _onlyFails = onlyFails;
        _viewIdx.Clear();
        for (int i = 0; i < _results.Count; i++)
            if (!onlyFails || _results[i].Status != InspectionStatus.Pass) _viewIdx.Add(i);
        _grid.RowCount = 0;
        _grid.RowCount = _viewIdx.Count;
        _grid.Invalidate();
    }

    private void UpdateStats()
    {
        int total = _results.Count, ok = _results.Count(r => r.Status == InspectionStatus.Pass);
        _statTotal.Value = total.ToString("N0");
        _statOk.Value = ok.ToString("N0");
        _statNg.Value = (total - ok).ToString("N0");
        _statYield.Value = total == 0 ? "—" : $"{100.0 * ok / total:0.#}";
        _gridTitle.Text = $"Historial ({total:N0})";
    }

    private void ShowVerdict(InspectionResult? r)
    {
        if (r is null)
        {
            _verdict.BackColor = Theme.Surface;
            _verdictText.Text = "—"; _verdictText.ForeColor = Theme.Disabled;
            _verdictSub.Text = "Aún no se ha revisado ninguna placa";
            _zoneResults.Items.Clear();
            return;
        }
        bool pass = r.Status == InspectionStatus.Pass;
        _verdict.BackColor = pass ? Theme.PassLight : Theme.FailLight;
        _verdictText.ForeColor = pass ? Theme.Pass : Theme.Fail;
        _verdictText.Text = r.Status switch { InspectionStatus.Pass => "✔  OK", InspectionStatus.Fail => "✖  DEFECTO", _ => "⚠  ERROR" };
        _verdictSub.Text = r.FileName;
        ShowZoneResults(r);
    }

    private void ShowZoneResults(InspectionResult r)
    {
        _zoneResults.BeginUpdate();
        _zoneResults.Items.Clear();
        void Add(string icon, string zone, string text, Color color)
        {
            var it = new ListViewItem(new[] { icon, zone, text }) { ForeColor = color, ToolTipText = text, UseItemStyleForSubItems = true };
            _zoneResults.Items.Add(it);
        }
        if (r.Status == InspectionStatus.Error) Add("⚠", "Imagen", r.Error ?? "Error", Theme.Fail);
        else if (!r.Registration.Success) Add("✖", "Alineación", "No se pudo alinear con la golden", Theme.Fail);
        else Add("✔", "Alineación", $"Movida {Math.Sqrt(r.Registration.Dx * r.Registration.Dx + r.Registration.Dy * r.Registration.Dy):0} px, girada {r.Registration.AngleDeg:0.0}°", Theme.SubText);
        foreach (var z in r.Rois.OrderBy(z => z.Pass))
            Add(z.Pass ? "✔" : "✖", z.RoiName, z.Message, z.Pass ? Theme.Pass : Theme.Fail);
        if (r.Photometric.Actions.Count > 0) Add("ⓘ", "Iluminación", r.Photometric.ToString(), Theme.SubText);
        _zoneResults.EndUpdate();
    }

    private async Task ShowResultAsync(InspectionResult result)
    {
        ShowVerdict(result);
        if (_batchCts is not null || _model is null || _modelDirty) return; // no re-procesar durante el lote
        int request = ++_viewRequest;
        _shownResult = result;
        var engine = new InspectionEngine(_model);
        using var lease = UseModel();
        try
        {
            var (bmp, clean) = await Task.Run<(Bitmap?, Bitmap?)>(() =>
            {
                if (!File.Exists(result.FilePath)) return (null, null);
                using var img = ImageIO.Read(result.FilePath);
                using var output = engine.Inspect(img, result.FilePath, OverlayMode.Full);
                return (output.Overlay?.ToBitmap(), output.Aligned?.ToBitmap());
            });
            if (request == _viewRequest) ShowBitmap(bmp, clean); else { bmp?.Dispose(); clean?.Dispose(); }
        }
        catch (Exception ex) { SetStatus("No se pudo mostrar la imagen: " + ex.Message); }
    }

    private void ShowBitmap(Bitmap? marked, Bitmap? clean)
    {
        var (oldMarked, oldClean) = (_inspectBitmap, _inspectClean);
        _inspectBitmap = marked;
        _inspectClean = clean;
        ApplyInspectImage();
        oldMarked?.Dispose();
        oldClean?.Dispose();
    }

    private void SetBusy(bool busy, bool batch)
    {
        _busy = busy;
        _btnOpen.Enabled = _btnSave.Enabled = !busy;
        _btnOne.Enabled = _btnFolder.Enabled = _btnFiles.Enabled = !busy;
        _btnStop.Enabled = busy && batch;
        _modeSetup.Enabled = !busy;
        _workers.Enabled = _saveNg.Enabled = !busy;
        Cursor = busy && !batch ? Cursors.WaitCursor : Cursors.Default;
        if (busy && batch) SetStatus("Revisando… puedes seguir mirando resultados mientras tanto.");
    }

    private void ChooseOutputFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Carpeta donde guardar informes y fotos de defectos", UseDescriptionForTitle = true, SelectedPath = _outputFolder };
        if (dlg.ShowDialog(this) == DialogResult.OK) { _outputFolder = dlg.SelectedPath; UpdateOutputLabel(); }
    }

    private void UpdateOutputLabel() => _outLabel.Text = "Se guardan en: " + _outputFolder;

    private void OpenOutputFolder()
    {
        var dir = Path.Combine(_outputFolder, SafeName(_recipe.Name));
        if (!Directory.Exists(dir)) dir = _outputFolder;
        if (!Directory.Exists(dir)) { Info("Todavía no hay resultados guardados."); return; }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }
}
