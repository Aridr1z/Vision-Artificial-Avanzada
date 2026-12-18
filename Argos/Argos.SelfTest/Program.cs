using Argos.SelfTest;
using Argos.Vision.Imaging;
using Argos.Vision.Inspection;
using Argos.Vision.Models;
using Argos.Vision.Pipeline;

// Uso: Argos.SelfTest <carpeta_salida> [n_lote] [todo|placa|pasta|lote]
// Las partes son independientes: se pueden lanzar a la vez (cada una con su carpeta). El lote mide velocidad: solo.
var outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "argos_selftest");
int batchCount = args.Length > 1 ? int.Parse(args[1]) : 200;
string part = args.Length > 2 ? args[2] : "todo";
Directory.CreateDirectory(outDir);

bool pasteOk = true;
if (part is "todo" or "pasta") pasteOk = PasteChecks.Run(Path.Combine(outDir, "pasta"));
if (part == "pasta") return pasteOk ? 0 : 1;

var imgDir = Path.Combine(outDir, "imagenes");
Directory.CreateDirectory(imgDir);

var variants = new List<Variant>
{
    new("01_ok_igual", Defect.None),
    new("02_ok_movida", Defect.None, Dx: 18, Dy: -12, AngleDeg: 1.5),
    new("03_ok_oscura_gamma", Defect.None, Dx: -10, Dy: 6, AngleDeg: -0.8, Gain: 0.75, Gamma: 1.3),
    new("04_ok_degradado_reflejo_palet", Defect.None, Dx: 8, Dy: 9, AngleDeg: 0.6, Gradient: true, GlareOnPallet: true),
    new("05_ok_desenfocada", Defect.None, Dx: 4, Dy: -3, Blur: 1.3),
    new("06_ok_rotada_4deg", Defect.None, Dx: -25, Dy: 15, AngleDeg: 4),
    new("07_ng_hueco_linea", Defect.LineGap, Dx: 12, Dy: 5, AngleDeg: 1, ExpectPass: false),
    new("08_ng_corte_fino", Defect.LineThinBreak, Dx: -6, Dy: 10, ExpectPass: false),
    new("09_ng_punto_pequeno", Defect.DotSmall, Dx: 5, Dy: 5, Gain: 1.15, ExpectPass: false),
    new("10_ng_sin_tornillo", Defect.ScrewMissing, Dx: -15, Dy: -8, AngleDeg: -1.2, ExpectPass: false),
    new("11_ng_reflejo_sobre_linea", Defect.None, Dx: 3, Dy: 2, GlareOnLine: true, ExpectPass: false),
    new("12_ng_falta_conector", Defect.ComponentMissing, Dx: 10, Dy: -6, AngleDeg: 0.7, ExpectPass: false),
    new("13_ng_ic_invertido", Defect.IcReversed, Dx: -8, Dy: 4, Gain: 0.85, ExpectPass: false),
    new("14_ng_led_color", Defect.LedWrongColor, Dx: 6, Dy: 6, AngleDeg: -0.5, ExpectPass: false),
    new("15_ng_objeto_extrano", Defect.ForeignObject, Dx: -4, Dy: -9, Gradient: true, ExpectPass: false),
};

var goldenPath = Path.Combine(outDir, "golden.png");
using (var golden = SyntheticBoard.Render(new Variant("golden", Defect.None)))
    ImageIO.Write(goldenPath, golden);
var recipe = SyntheticBoard.CreateRecipe(goldenPath);
var recipePath = Path.Combine(outDir, "receta.json");
recipe.Save(recipePath);
recipe = Recipe.Load(recipePath); // prueba de ida y vuelta del JSON

using var goldenImg = ImageIO.Read(recipe.GoldenImagePath);
using var model = GoldenModel.Build(recipe, goldenImg, InspectorFactory.CreateDefault());
Console.WriteLine($"Golden: {model.FullFeatures.KeyPoints.Length} puntos ORB, {model.Rois.Count} ROIs inspeccionables");
foreach (var w in model.Warnings) Console.WriteLine("  AVISO: " + w);
using (var teach = OverlayRenderer.DrawTeach(model)) ImageIO.Write(Path.Combine(outDir, "golden_ensenanza.jpg"), teach);

var engine = new InspectionEngine(model);
int ok = 0;
foreach (var v in variants)
{
    var path = Path.Combine(imgDir, v.Name + ".jpg");
    using (var img = SyntheticBoard.Render(v, seed: 7)) ImageIO.Write(path, img, 95);
    using var test = ImageIO.Read(path);
    using var output = engine.Inspect(test, path, OverlayMode.Small);
    var r = output.Result;
    if (output.Overlay is not null) ImageIO.Write(Path.Combine(outDir, v.Name + "_overlay.jpg"), output.Overlay);
    bool pass = r.Status == InspectionStatus.Pass;
    bool correct = pass == v.ExpectPass;
    if (correct) ok++;
    Console.WriteLine($"{(correct ? "✔" : "✘")} {v.Name,-32} {r.Status,-5} {r.ElapsedMs,6:0}ms  reg[{r.Registration.Method} dx={r.Registration.Dx:0.0} dy={r.Registration.Dy:0.0} ang={r.Registration.AngleDeg:0.00} inl={r.Registration.Inliers}]");
    Console.WriteLine($"     luminancia: {r.Photometric}");
    foreach (var roi in r.Rois.Where(x => !x.Pass || !correct))
        Console.WriteLine($"     {(roi.Pass ? "ok" : "NG")} {roi.RoiName}: {roi.Message}  [{string.Join(" ", roi.Metrics.Select(k => $"{k.Key}={k.Value}"))}]");
    if (!r.Registration.Success) Console.WriteLine("     " + r.Registration.Message);
    if (r.Error is not null) Console.WriteLine("     ERROR " + r.Error);
}
Console.WriteLine($"\nPrecisión: {ok}/{variants.Count}");

if (part == "placa") return ok == variants.Count ? 0 : 1;

// --- Rendimiento del lote concurrente ---
var files = Enumerable.Range(0, batchCount)
    .Select(i => Path.Combine(imgDir, variants[i % variants.Count].Name + ".jpg")).ToList();
var batch = new BatchProcessor(engine, new BatchOptions { OutputFolder = Path.Combine(outDir, "lote"), SaveFailImages = true });
var summary = await batch.RunAsync(files, new Progress<BatchProgress>(_ => { }), CancellationToken.None);
Console.WriteLine($"Lote: {summary.Total} imágenes en {summary.Elapsed.TotalSeconds:0.0}s = {summary.ImagesPerSecond:0.0} img/s " +
                  $"(PASS {summary.Passed}, FAIL {summary.Failed}, ERROR {summary.Errors}) con {Environment.ProcessorCount} núcleos");
Console.WriteLine("Fallos por ROI: " + string.Join(", ", summary.FailuresByRoi.Select(k => $"{k.Key}={k.Value}")));
Console.WriteLine("CSV: " + summary.CsvPath);
return ok == variants.Count && pasteOk ? 0 : 1;
