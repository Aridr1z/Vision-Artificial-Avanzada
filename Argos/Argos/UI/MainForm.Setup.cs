using Argos.Vision.Models;

namespace Argos.UI;

/// <summary>Asistente de configuración por pasos (panel derecho en modo "Configurar").</summary>
public sealed partial class MainForm
{
    private readonly List<StepPanel> _steps = new();
    private Label _goldenInfo = null!;
    private readonly Dictionary<RoiType, TileButton> _tiles = new();
    private readonly Dictionary<RoiShape, ChoiceButton> _shapeButtons = new();
    private Label _shapeLabel = null!;
    private ListView _zoneList = null!;
    private Label _cardPlaceholder = null!;
    private FlowLayoutPanel _card = null!;
    private TextBox _nameBox = null!;
    private Label _typeLabel = null!;
    private readonly Dictionary<Tolerance, ChoiceButton> _tolButtons = new();
    private Label _tolHelp = null!;
    private CheckBox _polarityCheck = null!;
    private CheckBox _enabledCheck = null!;
    private CheckBox _lockCheck = null!;
    private FlowLayoutPanel _pasteBox = null!;
    private ChoiceButton _brushPaste = null!, _brushBack = null!;
    private Label _brushInfo = null!;
    private TrackBar _sensitivity = null!;
    private PropertyGrid _paramGrid = null!;
    private FlowLayoutPanel _teachList = null!;
    private CheckBox? _showDetected;
    private Label _saveInfo = null!;

    private RoiType? _pendingType;          // tipo que se va a dibujar
    private RoiShape _shape = RoiShape.Rectangle;
    private bool _updatingCard;

    private void BuildSetupPanel()
    {
        int W = StepWidth;

        // ---------- Paso 1: golden ----------
        var s1 = AddStep(1, "Placa de referencia (golden)");
        int cw = s1.ContentWidth;
        s1.Body.Controls.Add(Para("Abre la foto de una placa que esté perfecta. Todas las placas se compararán contra ella.", cw));
        s1.Body.Controls.Add(Btn("Abrir imagen golden…", cw, FlatButton.Kind.Primary, OpenGolden));
        _goldenInfo = Para("", cw, Theme.Small);
        s1.Body.Controls.Add(_goldenInfo);
        s1.Body.Controls.Add(Para("¿Ya tienes una receta guardada? Usa «Abrir receta…» arriba a la derecha.", cw, Theme.Small));

        // ---------- Paso 2: zona de la placa ----------
        var s2 = AddStep(2, "Zona de la placa (alineación)");
        s2.Body.Controls.Add(Para("Las placas pueden llegar un poco movidas o giradas. Marca dónde está la placa y Argos " +
                                  "enderezará cada imagen automáticamente. Encierra solo la placa, sin el palet de metal: " +
                                  "así sus reflejos no confunden la alineación.", cw));
        s2.Body.Controls.Add(Btn("⌖  Marcar la zona de la placa", cw, FlatButton.Kind.Primary, () => StartDrawing(RoiType.RegistrationArea, RoiShape.Rectangle)));
        s2.Body.Controls.Add(Para("Si no la marcas, se usará la imagen completa.", cw, Theme.Small));
        var regGrid = new PropertyGrid { Width = cw, Height = S(300), ToolbarVisible = false, HelpVisible = true, PropertySort = PropertySort.Categorized };
        regGrid.PropertyValueChanged += (_, _) => Commit();
        s2.Body.Controls.Add(AdvancedToggle("Opciones avanzadas de alineación y luz", regGrid));
        s2.Body.Controls.Add(regGrid);
        regGrid.VisibleChanged += (_, _) => { if (regGrid.Visible) regGrid.SelectedObject = _recipe; };

        // ---------- Paso 3: zonas ----------
        var s3 = AddStep(3, "¿Qué quieres revisar?");
        s3.Body.Controls.Add(Para("1. Elige qué revisar  →  2. Elige la forma  →  3. Dibújala", cw, Theme.Bold, Theme.Text));
        var tiles = new FlowLayoutPanel { MaximumSize = new System.Drawing.Size(cw, 0), AutoSize = true, Margin = Padding.Empty, WrapContents = true };
        int tw = (cw - S(6)) / 2;
        int n = 0;
        foreach (var info in RoiCatalog.Inspectable)
        {
            var t = new TileButton { Text = info.Title, Description = info.Description, Glyph = info.Glyph, AccentColor = info.Color, Size = new System.Drawing.Size(tw, S(66)) };
            t.Margin = new Padding(0, 0, n++ % 2 == 0 ? S(6) : 0, S(6));
            t.Click += (_, _) => StartDrawing(info.Type, info.DefaultShape);
            _tips.SetToolTip(t, info.DrawHint);
            _tiles[info.Type] = t;
            tiles.Controls.Add(t);
        }
        s3.Body.Controls.Add(tiles);

        s3.Body.Controls.Add(new Label { Text = "Forma de la zona", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, Margin = new Padding(0, S(6), 0, S(2)) });
        var shapes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        int sw = (cw - S(4) * 4) / 5;
        foreach (var (shape, glyph) in new[] { (RoiShape.Rectangle, "▭"), (RoiShape.Circle, "◯"), (RoiShape.Ellipse, "⬭"), (RoiShape.Triangle, "△"), (RoiShape.Polygon, "⬠") })
        {
            var b = new ChoiceButton(glyph, shape) { Size = new System.Drawing.Size(sw, S(36)) };
            if (shape == RoiShape.Polygon) b.Margin = new Padding(0, S(2), 0, S(2));
            b.Font = Theme.Glyph;
            b.Click += (_, _) => SetShape(shape);
            _tips.SetToolTip(b, RoiCatalog.ShapeName(shape));
            _shapeButtons[shape] = b;
            shapes.Controls.Add(b);
        }
        s3.Body.Controls.Add(shapes);
        _shapeLabel = Para("", cw, Theme.Small);
        s3.Body.Controls.Add(_shapeLabel);

        s3.Body.Controls.Add(new Label { Text = "Zonas creadas", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, Margin = new Padding(0, S(8), 0, S(2)) });
        _zoneList = new ListView
        {
            Width = cw, Height = S(170), View = View.Details, FullRowSelect = true, HideSelection = false,
            MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle,
            SmallImageList = BuildTypeIcons()
        };
        _zoneList.Columns.Add("Zona", (int)(cw * 0.33));
        _zoneList.Columns.Add("Qué revisa", (int)(cw * 0.31));
        _zoneList.Columns.Add("Forma", (int)(cw * 0.16));
        _zoneList.Columns.Add("Fija", (int)(cw * 0.12), HorizontalAlignment.Center);
        _zoneList.MouseClick += (_, e) =>
        {
            var hit = _zoneList.HitTest(e.Location);
            if (e.Button != MouseButtons.Left || hit.Item?.Tag is not Roi roi || hit.Item.SubItems.IndexOf(hit.SubItem) != LockColumn) return;
            BeginInvoke(() => SetLocked(roi, !roi.Locked)); // la lista se rehace: mejor fuera de su propio evento
        };
        _zoneList.SelectedIndexChanged += (_, _) =>
        {
            if (_updatingCard) return;
            var roi = _zoneList.SelectedItems.Count > 0 ? _zoneList.SelectedItems[0].Tag as Roi : null;
            if (!ReferenceEquals(roi, _canvas.SelectedRoi)) _canvas.Select(roi);
        };
        s3.Body.Controls.Add(_zoneList);
        s3.Body.Controls.Add(Para("Clic en el candado de una zona para bloquearla o desbloquearla.", cw, Theme.Small));
        BuildZoneCard(s3.Body, cw);

        // ---------- Paso 4: probar ----------
        var s4 = AddStep(4, "Probar con la golden");
        s4.Body.Controls.Add(Para("Comprueba que Argos entiende cada zona antes de inspeccionar. Si algo no se detecta bien, " +
                                  "te lo dirá aquí con una sugerencia.", cw));
        s4.Body.Controls.Add(Btn("✔  Probar ahora", cw, FlatButton.Kind.Primary, TestGolden));
        _showDetected = new CheckBox { Text = "Mostrar lo que se detecta en la imagen", AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
        _tips.SetToolTip(_showDetected, "La pasta detectada se pinta en magenta y el eje de las líneas en amarillo.");
        _showDetected.CheckedChanged += (_, _) => UpdateCanvasImage();
        s4.Body.Controls.Add(_showDetected);
        s4.Body.Controls.Add(Para("Pasta detectada en magenta, eje de las líneas en amarillo.", cw, Theme.Small));
        _teachList = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        s4.Body.Controls.Add(_teachList);

        // ---------- Paso 5: guardar ----------
        var s5 = AddStep(5, "Guardar receta");
        s5.Body.Controls.Add(Para("Guarda la receta para usarla otro día o en otra computadora (guarda la golden en la misma carpeta).", cw));
        var saveRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        saveRow.Controls.Add(Btn("Guardar", (cw - S(6)) / 2, FlatButton.Kind.Primary, () => SaveRecipe(false)));
        saveRow.Controls.Add(Btn("Guardar como…", (cw - S(6)) / 2, FlatButton.Kind.Secondary, () => SaveRecipe(true)));
        s5.Body.Controls.Add(saveRow);
        _saveInfo = Para("", cw, Theme.Small);
        s5.Body.Controls.Add(_saveInfo);

        // ---------- Paso 6: inspeccionar ----------
        var s6 = AddStep(6, "Inspeccionar placas");
        s6.Body.Controls.Add(Para("Todo listo. En la pantalla de inspección puedes revisar una imagen o una carpeta completa (miles de imágenes).", cw));
        s6.Body.Controls.Add(Btn("▶  Ir a inspección", cw, FlatButton.Kind.Primary, () => SetMode(true)));

        // ---------- Lienzo ----------
        _canvas.ShapeDrawn += OnShapeDrawn;
        _canvas.SelectionChanged += (_, _) => { StopBrush(); UpdateZoneCard(); SyncListSelection(); };
        _canvas.RoiModified += (_, _) => { _modelDirty = true; };
        _canvas.EditCompleted += (_, _) => Commit();
        _canvas.LockedEditAttempted += (_, _) => WarnLocked();
        _canvas.MarkPainted += OnMarkPainted;
        _canvas.MarksCompleted += (_, _) => OnMarksCompleted();
        _canvas.DeleteRequested += (_, _) => DeleteSelectedZone();
        _canvas.RoiColor = r => RoiCatalog.Get(r.Type).Color;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && _pendingType is not null && !_inspectMode) { CancelDrawing(); }
            else if (e.KeyCode == Keys.Escape && !_inspectMode) StopBrush();
        };
        SetShape(RoiShape.Rectangle);
        ExpandStep(0);
    }

    private StepPanel AddStep(int number, string title)
    {
        var step = new StepPanel(number, title, StepWidth);
        int index = _steps.Count;
        step.HeaderClicked += (_, _) =>
        {
            if (step.State == StepState.Locked)
            {
                SetStatus($"Completa antes los pasos anteriores.");
                return;
            }
            if (step.Expanded) step.Expanded = false; else ExpandStep(index);
        };
        _steps.Add(step);
        _setupFlow.Controls.Add(step);
        return step;
    }

    private void ExpandStep(int index)
    {
        for (int i = 0; i < _steps.Count; i++)
            _steps[i].Expanded = i == index && _steps[i].State != StepState.Locked;
        if (index < _steps.Count && _steps[index].Expanded) _setupFlow.ScrollControlIntoView(_steps[index]);
        UpdateHintForStep(index);
    }

    private void UpdateHintForStep(int index)
    {
        if (_pendingType is not null) return;
        SetHint(index switch
        {
            0 => "Empieza abriendo la foto de una placa buena (golden).",
            1 => "Marca un rectángulo alrededor de la placa para que Argos pueda enderezar las imágenes.",
            2 => "Elige qué revisar en el panel derecho y dibuja la zona sobre la imagen. Clic en una zona para editarla.",
            3 => "Pulsa «Probar ahora» para comprobar que todas las zonas se entienden bien.",
            4 => "Guarda la receta para no perder tu trabajo.",
            _ => "Pasa a inspección para revisar placas."
        });
    }

    /// <summary>Estados de los pasos: qué está hecho, qué falta y qué aún no se puede hacer.</summary>
    private void RefreshSteps()
    {
        if (_steps.Count == 0) return;
        bool hasGolden = _goldenMat is not null;
        int zones = _recipe.Rois.Count(r => r.IsInspectable);
        bool hasBoard = _recipe.Rois.Any(r => r.Type == RoiType.RegistrationArea && r.Enabled);

        Set(0, hasGolden ? StepState.Done : StepState.Pending,
            hasGolden ? $"{Path.GetFileName(_recipe.GoldenImagePath)} · {_goldenMat!.Width}×{_goldenMat.Height}" : "Pendiente: abre una imagen");
        _goldenInfo.Text = hasGolden ? $"✔ Cargada: {_recipe.GoldenImagePath}" : "";

        Set(1, !hasGolden ? StepState.Locked : hasBoard ? StepState.Done : StepState.Pending,
            !hasGolden ? "Necesita el paso 1" : hasBoard ? "Zona de la placa marcada" : "Recomendado (opcional)");

        Set(2, !hasGolden ? StepState.Locked : zones > 0 ? StepState.Done : StepState.Pending,
            !hasGolden ? "Necesita el paso 1" : zones > 0 ? $"{zones} zona(s) para revisar" : "Crea al menos una zona");

        bool tested = _model is not null && !_modelDirty;
        bool warnings = tested && _model!.Warnings.Count > 0;
        Set(3, zones == 0 ? StepState.Locked : !tested ? StepState.Pending : warnings ? StepState.Warning : StepState.Done,
            zones == 0 ? "Necesita zonas" : !tested ? "Pulsa «Probar ahora»" : warnings ? $"{_model!.Warnings.Count} aviso(s): revisa" : "Todo se detecta bien");

        bool saved = _recipePath is not null && !_recipeDirty;
        Set(4, zones == 0 ? StepState.Locked : saved ? StepState.Done : StepState.Pending,
            zones == 0 ? "Necesita zonas" : saved ? "Guardada: " + Path.GetFileName(_recipePath) : "Cambios sin guardar");
        _saveInfo.Text = _recipePath is null ? "Aún no se ha guardado." : (saved ? "✔ Guardada en " : "Última vez en ") + _recipePath;

        Set(5, zones == 0 ? StepState.Locked : StepState.Pending, zones == 0 ? "Necesita zonas" : "Listo para inspeccionar");

        void Set(int i, StepState st, string text) { _steps[i].State = st; _steps[i].StatusText = text; }
    }

    // =====================================================================
    // Dibujo de zonas
    // =====================================================================

    private void StartDrawing(RoiType type, RoiShape defaultShape)
    {
        if (_goldenMat is null) { Info("Primero abre la imagen golden (paso 1)."); return; }
        StopBrush();
        _pendingType = type;
        foreach (var (t, tile) in _tiles) tile.Checked = t == type;
        SetShape(defaultShape);
        _canvas.Focus();
    }

    private void SetShape(RoiShape shape)
    {
        _shape = shape;
        foreach (var (s, b) in _shapeButtons) b.Checked = s == shape;
        string how = shape switch
        {
            RoiShape.Triangle => "haz 3 clics en las esquinas",
            RoiShape.Polygon => "clic en cada esquina; doble clic o Enter para cerrar",
            RoiShape.Circle => "arrastra desde el centro hacia afuera",
            _ => "arrastra sobre la imagen"
        };
        _shapeLabel.Text = $"{RoiCatalog.ShapeName(shape)}: {how}.";
        if (_pendingType is { } type)
        {
            var info = RoiCatalog.Get(type);
            _canvas.Tool = shape switch
            {
                RoiShape.Circle => CanvasTool.Circle, RoiShape.Ellipse => CanvasTool.Ellipse,
                RoiShape.Triangle => CanvasTool.Triangle, RoiShape.Polygon => CanvasTool.Polygon, _ => CanvasTool.Rectangle
            };
            SetHint($"Dibujando «{info.Title}» ({RoiCatalog.ShapeName(shape).ToLower()}): {how}. {info.DrawHint}  Esc = cancelar.");
        }
    }

    private void CancelDrawing()
    {
        _pendingType = null;
        foreach (var tile in _tiles.Values) tile.Checked = false;
        _canvas.Tool = CanvasTool.Select;
        SetHint("Dibujo cancelado. Haz clic en una zona para editarla o elige qué revisar para crear otra.");
    }

    private void OnShapeDrawn(RoiShape shape, List<RoiPoint> pts)
    {
        if (_pendingType is not { } type) return;
        var info = RoiCatalog.Get(type);
        var roi = new Roi { Shape = shape, Type = type, Name = NextName(info.Prefix) };
        roi.Points.AddRange(pts);
        _recipe.Rois.Add(roi);
        CancelDrawing();
        _canvas.Select(roi);
        Commit();
        SetHint($"Zona «{roi.Name}» creada. Puedes moverla, ajustar sus esquinas o cambiar la tolerancia en el panel. Para crear otra, elige qué revisar.");
        if (type == RoiType.RegistrationArea) ExpandStep(2);
    }

    private string NextName(string prefix)
    {
        int i = 1;
        while (_recipe.Rois.Any(r => r.Name == $"{prefix}_{i}")) i++;
        return $"{prefix}_{i}";
    }

    private void DeleteSelectedZone()
    {
        if (_canvas.SelectedRoi is not { } roi) return;
        if (roi.Locked) { WarnLocked(); return; }
        _recipe.Rois.Remove(roi);
        _canvas.Select(null);
        Commit();
        SetStatus($"Zona «{roi.Name}» eliminada (Ctrl+Z para deshacer).");
    }

    private void DuplicateSelectedZone()
    {
        if (_canvas.SelectedRoi is not { } roi) return;
        var copy = new Recipe { Rois = { roi } }.Clone().Rois[0];
        copy.Name = NextName(RoiCatalog.Get(roi.Type).Prefix);
        copy.Locked = false;
        copy.Segmentation?.Marks.Clear(); // las marcas son de la pasta original, no de la copia
        copy.Translate(25, 25);
        _recipe.Rois.Add(copy);
        _canvas.Select(copy);
        Commit();
        SetHint($"«{copy.Name}» es una copia. Arrástrala a su sitio.");
    }

    // =====================================================================
    // Lista y tarjeta de la zona seleccionada
    // =====================================================================

    private ImageList BuildTypeIcons()
    {
        var list = new ImageList { ImageSize = new System.Drawing.Size(S(14), S(14)), ColorDepth = ColorDepth.Depth32Bit };
        foreach (var info in RoiCatalog.Inspectable.Append(RoiCatalog.Board))
        {
            var bmp = new Bitmap(list.ImageSize.Width, list.ImageSize.Height);
            using (var g = Graphics.FromImage(bmp))
            using (var b = new SolidBrush(info.Color))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(b, 1, 1, bmp.Width - 3, bmp.Height - 3);
            }
            list.Images.Add(info.Type.ToString(), bmp);
        }
        return list;
    }

    private void RefreshZoneList()
    {
        if (_zoneList is null) return;
        _updatingCard = true;
        _zoneList.BeginUpdate();
        _zoneList.Items.Clear();
        foreach (var r in _recipe.Rois)
        {
            var info = RoiCatalog.Get(r.Type);
            var item = new ListViewItem(new[] { r.Name, info.Title, RoiCatalog.ShapeName(r.Shape), r.Locked ? "🔒" : "🔓" }, r.Type.ToString())
            {
                Tag = r, ForeColor = r.Enabled ? Theme.Text : Theme.Disabled
            };
            if (!r.Enabled) item.SubItems[1].Text += " (apagada)";
            _zoneList.Items.Add(item);
        }
        _zoneList.EndUpdate();
        _updatingCard = false;
        SyncListSelection();
    }

    private void SyncListSelection()
    {
        if (_zoneList is null) return;
        _updatingCard = true;
        foreach (ListViewItem it in _zoneList.Items)
        {
            bool sel = ReferenceEquals(it.Tag, _canvas.SelectedRoi);
            it.Selected = sel;
            if (sel) it.EnsureVisible();
        }
        _updatingCard = false;
    }

    private void BuildZoneCard(Control parent, int cw)
    {
        _cardPlaceholder = Para("Haz clic en una zona de la imagen o de la lista para editarla.", cw, Theme.Small);
        parent.Controls.Add(_cardPlaceholder);

        _card = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Window,
            Padding = new Padding(S(10)), Margin = new Padding(0, S(8), 0, 0), Visible = false
        };
        int iw = cw - S(20);
        _card.Controls.Add(new Label { Text = "Zona seleccionada", AutoSize = true, Font = Theme.Title, ForeColor = Theme.Text });
        _typeLabel = Para("", iw, Theme.Small);
        _card.Controls.Add(_typeLabel);

        _card.Controls.Add(new Label { Text = "Nombre", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, Margin = new Padding(0, S(4), 0, 0) });
        _nameBox = new TextBox { Width = iw, Font = Theme.Base };
        _nameBox.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ApplyName(); } };
        _nameBox.Leave += (_, _) => ApplyName();
        _card.Controls.Add(_nameBox);

        _card.Controls.Add(new Label { Text = "Tolerancia", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text, Margin = new Padding(0, S(8), 0, 0) });
        var tolRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        int tw = (iw - S(8)) / 3;
        foreach (var t in Enum.GetValues<Tolerance>())
        {
            var b = new ChoiceButton(RoiCatalog.ToleranceName(t), t) { Size = new System.Drawing.Size(tw, S(32)) };
            b.Click += (_, _) => ApplyTolerance(t);
            _tips.SetToolTip(b, RoiCatalog.ToleranceHelp(t));
            _tolButtons[t] = b;
            tolRow.Controls.Add(b);
        }
        _card.Controls.Add(tolRow);
        _tolHelp = Para("", iw, Theme.Small);
        _card.Controls.Add(_tolHelp);

        _polarityCheck = new CheckBox { Text = "Revisar orientación (que no esté al revés)", AutoSize = true };
        _polarityCheck.CheckedChanged += (_, _) =>
        {
            if (_updatingCard || _canvas.SelectedRoi?.Params is not ComponentParams cp) return;
            cp.CheckPolarity = _polarityCheck.Checked;
            Commit();
        };
        _card.Controls.Add(_polarityCheck);

        _enabledCheck = new CheckBox { Text = "Zona activa", AutoSize = true };
        _tips.SetToolTip(_enabledCheck, "Desmárcala para dejar de revisar esta zona sin borrarla.");
        _enabledCheck.CheckedChanged += (_, _) =>
        {
            if (_updatingCard || _canvas.SelectedRoi is not { } r) return;
            r.Enabled = _enabledCheck.Checked;
            Commit();
        };
        _card.Controls.Add(_enabledCheck);

        _lockCheck = new CheckBox { Text = "Bloquear (no se mueve ni se borra)", AutoSize = true };
        _tips.SetToolTip(_lockCheck, "Con la zona bloqueada, arrastrar sobre ella mueve la vista, no la zona.");
        _lockCheck.CheckedChanged += (_, _) =>
        {
            if (_updatingCard || _canvas.SelectedRoi is not { } r) return;
            SetLocked(r, _lockCheck.Checked);
        };
        _card.Controls.Add(_lockCheck);
        BuildPasteBox(iw);

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(6), 0, 0) };
        row.Controls.Add(Btn("⧉  Duplicar", (iw - S(6)) / 2, FlatButton.Kind.Secondary, DuplicateSelectedZone, "Crear una copia de esta zona"));
        row.Controls.Add(Btn("Eliminar", (iw - S(6)) / 2, FlatButton.Kind.Danger, DeleteSelectedZone, "Eliminar la zona (Supr). Ctrl+Z deshace."));
        _card.Controls.Add(row);

        _paramGrid = new PropertyGrid { Width = iw, Height = S(300), ToolbarVisible = false, HelpVisible = true, PropertySort = PropertySort.Alphabetical };
        _paramGrid.PropertyValueChanged += (_, _) => Commit();
        _card.Controls.Add(AdvancedToggle("Opciones avanzadas", _paramGrid));
        _card.Controls.Add(_paramGrid);
        parent.Controls.Add(_card);
    }

    /// <summary>Ajuste de la detección de pasta enseñando con pinceles, sin parámetros técnicos.</summary>
    private void BuildPasteBox(int iw)
    {
        _pasteBox = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, S(8), 0, 0) };
        _pasteBox.Controls.Add(new Label { Text = "¿No detecta bien la pasta? Enséñale", AutoSize = true, Font = Theme.Bold, ForeColor = Theme.Text });
        _pasteBox.Controls.Add(Para("Pinta un poco de pasta y un poco de lo que no es. Marca partes claras y oscuras de las dos " +
                                    "(muy útil sobre el procesador u otro metal brillante).", iw, Theme.Small));
        var brushes = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        int bw = (iw - S(4)) / 2;
        _brushPaste = new ChoiceButton("✎ Esto es pasta") { Size = new System.Drawing.Size(bw, S(34)) };
        _brushBack = new ChoiceButton("✎ Esto NO es pasta") { Size = new System.Drawing.Size(bw, S(34)), Margin = new Padding(0, S(2), 0, S(2)) };
        _brushPaste.Click += (_, _) => ToggleBrush(CanvasTool.BrushPaste);
        _brushBack.Click += (_, _) => ToggleBrush(CanvasTool.BrushBackground);
        brushes.Controls.Add(_brushPaste);
        brushes.Controls.Add(_brushBack);
        _pasteBox.Controls.Add(brushes);
        _brushInfo = Para("", iw, Theme.Small);
        _pasteBox.Controls.Add(_brushInfo);
        _pasteBox.Controls.Add(Btn("Borrar marcas", iw, FlatButton.Kind.Secondary, ClearMarks, "Vuelve a la detección automática en esta zona."));

        _pasteBox.Controls.Add(new Label { Text = "Detectar:   menos pasta  ◄ ►  más pasta", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, S(6), 0, 0) });
        _sensitivity = new TrackBar { Minimum = -50, Maximum = 50, TickFrequency = 10, SmallChange = 5, LargeChange = 10, Width = iw, BackColor = Theme.Window };
        _sensitivity.ValueChanged += (_, _) =>
        {
            if (_updatingCard || _canvas.SelectedRoi?.Segmentation is not { } seg) return;
            seg.Sensitivity = _sensitivity.Value;
            _modelDirty = true;
            ShowDetected();
            QueueTeachRefresh();
        };
        // Un solo punto de deshacer por ajuste, no uno por cada valor intermedio.
        _sensitivity.MouseUp += (_, _) => CommitSensitivity();
        _sensitivity.KeyUp += (_, _) => CommitSensitivity();
        _sensitivity.Leave += (_, _) => CommitSensitivity();
        _pasteBox.Controls.Add(_sensitivity);
        _card.Controls.Add(_pasteBox);
    }

    private void CommitSensitivity()
    {
        if (_canvas.SelectedRoi is not { Segmentation: { } seg } roi) return;
        if (_committed.Rois.FirstOrDefault(r => r.Name == roi.Name)?.Segmentation?.Sensitivity != seg.Sensitivity) Commit();
    }

    private void UpdatePasteBox(Roi roi)
    {
        var seg = roi.Segmentation;
        _pasteBox.Visible = seg is not null;
        if (seg is null) return;
        _sensitivity.Value = Math.Clamp(seg.Sensitivity, -50, 50);
        int paste = seg.Marks.Count(m => m.IsPaste), back = seg.Marks.Count - paste;
        _brushInfo.Text = (paste, back) switch
        {
            (0, 0) => "Sin marcas: detección automática.",
            (0, _) => "Falta marcar algo de pasta.",
            (_, 0) => "✔ Pasta marcada. Marca también lo que no es pasta: mejora mucho.",
            _ => "✔ Aprendido de tus marcas."
        };
    }

    private void ToggleBrush(CanvasTool tool)
    {
        if (_canvas.SelectedRoi?.Segmentation is null) return;
        if (_canvas.Tool == tool) { StopBrush(); return; }
        if (_pendingType is not null) CancelDrawing();
        _canvas.Tool = tool;
        _brushPaste.Checked = tool == CanvasTool.BrushPaste;
        _brushBack.Checked = tool == CanvasTool.BrushBackground;
        ShowDetected();
        SetHint((tool == CanvasTool.BrushPaste ? "Pinta encima de la PASTA" : "Pinta encima de lo que NO es pasta") +
                " dentro de la zona seleccionada. Acércate con la rueda para un trazo más fino.  Esc = terminar.");
        _canvas.Focus();
    }

    private void StopBrush()
    {
        if (_canvas.Tool is not (CanvasTool.BrushPaste or CanvasTool.BrushBackground)) return;
        _canvas.Tool = CanvasTool.Select;
        _brushPaste.Checked = _brushBack.Checked = false;
        UpdateHintForStep(2);
    }

    private bool _marksChanged;

    private void OnMarkPainted(PointF p, float radius, bool isPaste)
    {
        if (_canvas.SelectedRoi is not { Segmentation: { } seg } roi) return;
        if (!RoiGeometry.Contains(roi.Shape, roi.Points, p.X, p.Y)) { SetStatus($"Pinta dentro de la zona «{roi.Name}»."); return; }
        // Repintar con el otro pincel corrige lo anterior.
        seg.Marks.RemoveAll(m => m.IsPaste != isPaste && Math.Abs(m.X - p.X) < (m.Radius + radius) && Math.Abs(m.Y - p.Y) < (m.Radius + radius));
        seg.Marks.Add(new PasteMark(p.X, p.Y, radius, isPaste));
        _marksChanged = true;
    }

    private void OnMarksCompleted()
    {
        if (!_marksChanged) return;
        _marksChanged = false;
        Commit();
    }

    private void ClearMarks()
    {
        StopBrush();
        if (_canvas.SelectedRoi?.Segmentation is not { Marks.Count: > 0 } seg) return;
        seg.Marks.Clear();
        Commit();
        SetStatus("Marcas borradas (Ctrl+Z para recuperarlas).");
    }

    private void ShowDetected() { if (_showDetected is not null) _showDetected.Checked = true; }

    private const int LockColumn = 3;

    /// <summary>Bloquea o desbloquea una sola zona.</summary>
    private void SetLocked(Roi roi, bool locked)
    {
        if (roi.Locked == locked || !_recipe.Rois.Contains(roi)) return;
        roi.Locked = locked;
        Commit();
        SetStatus(locked ? $"«{roi.Name}» bloqueada." : $"«{roi.Name}» desbloqueada.");
    }

    private void WarnLocked() => SetStatus($"«{_canvas.SelectedRoi?.Name}» está bloqueada. Haz clic en su candado de la tabla para cambiarla.");

    private void UpdateZoneCard()
    {
        if (_card is null) return;
        var roi = _canvas.SelectedRoi;
        _card.Visible = roi is not null;
        _cardPlaceholder.Visible = roi is null;
        if (roi is null) return;

        _updatingCard = true;
        var info = RoiCatalog.Get(roi.Type);
        _typeLabel.Text = $"{info.Glyph}  {info.Title} · {RoiCatalog.ShapeName(roi.Shape)} — {info.Description.ToLower()}.";
        _nameBox.Text = roi.Name;
        bool hasTol = roi.Type != RoiType.RegistrationArea;
        var tol = hasTol ? RoiCatalog.Detect(roi) : null;
        foreach (var (t, b) in _tolButtons) { b.Checked = tol == t; b.Visible = hasTol; }
        _tolHelp.Visible = hasTol;
        _tolHelp.Text = tol is { } tt ? RoiCatalog.ToleranceHelp(tt) : "Personalizada (cambiada en opciones avanzadas).";
        _polarityCheck.Visible = roi.Params is ComponentParams;
        _polarityCheck.Checked = roi.Params is ComponentParams { CheckPolarity: true };
        _enabledCheck.Checked = roi.Enabled;
        _lockCheck.Checked = roi.Locked;
        UpdatePasteBox(roi);
        _paramGrid.SelectedObject = roi.Params;
        _updatingCard = false;
    }

    private void ApplyName()
    {
        if (_updatingCard || _canvas.SelectedRoi is not { } roi) return;
        var name = _nameBox.Text.Trim();
        if (name == roi.Name) return;
        if (name.Length == 0 || _recipe.Rois.Any(r => !ReferenceEquals(r, roi) && r.Name == name))
        {
            SetStatus(name.Length == 0 ? "El nombre no puede estar vacío." : $"Ya existe una zona llamada «{name}».");
            _nameBox.Text = roi.Name;
            return;
        }
        roi.Name = name;
        Commit();
    }

    private void ApplyTolerance(Tolerance t)
    {
        if (_canvas.SelectedRoi is not { } roi) return;
        RoiCatalog.Apply(roi, t);
        Commit();
        SetStatus($"Tolerancia «{RoiCatalog.ToleranceName(t)}» aplicada a {roi.Name}.");
    }

    // =====================================================================
    // Paso 4: prueba con la golden
    // =====================================================================

    private void TestGolden()
    {
        var model = EnsureModel(showErrors: true);
        if (model is null) return;
        _teachList.Controls.Clear();
        int cw = _steps[3].ContentWidth;
        var byRoi = model.Rois.ToDictionary(r => r.Roi.Name);
        foreach (var roi in _recipe.Rois.Where(r => r.IsInspectable))
        {
            string text; Color color;
            if (!byRoi.TryGetValue(roi.Name, out var g)) { text = $"⚠  {roi.Name}: forma no válida, vuelve a dibujarla."; color = Theme.Warn; }
            else if (g.TeachWarning is { } w) { text = $"⚠  {roi.Name}: {w}."; color = Theme.Warn; }
            else { text = $"✔  {roi.Name}: lista."; color = Theme.Pass; }
            _teachList.Controls.Add(Para(text, cw, Theme.Base, color));
        }
        foreach (var w in model.Warnings.Where(w => !w.StartsWith("ROI '")))
            _teachList.Controls.Add(Para("⚠  " + w, cw, Theme.Base, Theme.Warn));
        if (model.Warnings.Count > 0)
            _teachList.Controls.Add(Para("Sugerencia: para pasta, usa los pinceles «Esto es pasta» / «Esto NO es pasta» de la zona, o prueba otro «Channel» o «Polarity» en Opciones avanzadas de la zona y vuelve a probar.", cw, Theme.Small));
        if (_showDetected is not null) _showDetected.Checked = true;
        UpdateCanvasImage();
        RefreshSteps();
        SetStatus(model.Warnings.Count == 0 ? "Prueba correcta: todas las zonas se detectan bien." : $"Prueba con {model.Warnings.Count} aviso(s).");
    }

    private void UpdateCanvasImage()
    {
        bool show = _showDetected?.Checked == true;
        if (show && (_teachBitmap is null || _modelDirty)) EnsureModel(showErrors: false);
        _canvas.Image = show && _teachBitmap is not null && !_modelDirty ? _teachBitmap : _goldenBitmap;
    }
}
