using System.Collections.Concurrent;
using System.Diagnostics;
using Argos.Vision.Imaging;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Pipeline;

public sealed class BatchOptions
{
    /// <summary>Hilos de inspección. Por defecto: núcleos - 1 (deja uno libre para la UI y la carga).</summary>
    public int Workers { get; set; } = Math.Max(1, Environment.ProcessorCount - 1);
    /// <summary>Hilos que leen y decodifican imágenes del disco.</summary>
    public int Loaders { get; set; } = Math.Clamp(Environment.ProcessorCount / 4, 1, 3);
    /// <summary>Imágenes decodificadas en espera como máximo: limita la RAM en un laptop.</summary>
    public int QueueCapacity { get; set; } = 0; // 0 = 2 × Workers
    public string? OutputFolder { get; set; }
    public bool SaveFailImages { get; set; } = true;
}

public sealed record BatchProgress(int Total, int Processed, int Passed, int Failed, int Errors,
    double ImagesPerSecond, TimeSpan Elapsed);

public sealed class BatchSummary
{
    public int Total { get; init; }
    public int Passed { get; init; }
    public int Failed { get; init; }
    public int Errors { get; init; }
    public TimeSpan Elapsed { get; init; }
    public bool Cancelled { get; init; }
    public IReadOnlyDictionary<string, int> FailuresByRoi { get; init; } = new Dictionary<string, int>();
    public string? CsvPath { get; init; }
    public double ImagesPerSecond => Elapsed.TotalSeconds > 0 ? (Passed + Failed + Errors) / Elapsed.TotalSeconds : 0;
}

/// <summary>
/// Inspección masiva (miles de imágenes) con patrón Productor-Consumidor en 3 etapas,
/// unidas por colecciones concurrentes acotadas (BlockingCollection sobre ConcurrentQueue):
///
///   [rutas] → Cargadores (E/S + decodificación) → cola acotada de imágenes →
///             Inspectores (N hilos, CPU)         → cola de resultados →
///             Escritor (1 hilo: CSV, imágenes NG, estadísticas)
///
/// - La capacidad acotada aplica contrapresión: si los inspectores van lentos, los cargadores
///   esperan, y la memoria se mantiene estable aunque sean 5000 imágenes.
/// - OpenCV se fija a 1 hilo interno: el paralelismo es por imagen, sin sobre-suscripción.
/// - Un único escritor evita locks sobre el archivo CSV.
/// - Los resultados también se publican en <see cref="Results"/> (ConcurrentQueue) para que la UI
///   los consuma a su ritmo (patrón Observer desacoplado mediante cola).
/// </summary>
public sealed class BatchProcessor
{
    private readonly InspectionEngine _engine;
    private readonly BatchOptions _options;

    public ConcurrentQueue<InspectionResult> Results { get; } = new();

    public BatchProcessor(InspectionEngine engine, BatchOptions options)
    {
        _engine = engine;
        _options = options;
    }

    private sealed record LoadedImage(string Path, Mat? Image, string? Error);
    private sealed record Processed(InspectionResult Result, Mat? Overlay);

    public async Task<BatchSummary> RunAsync(IReadOnlyList<string> files, IProgress<BatchProgress>? progress,
        CancellationToken ct)
    {
        int workers = Math.Max(1, _options.Workers);
        int loaders = Math.Max(1, _options.Loaders);
        int capacity = _options.QueueCapacity > 0 ? _options.QueueCapacity : workers * 2;

        var paths = new BlockingCollection<string>(new ConcurrentQueue<string>(files));
        paths.CompleteAdding();
        var images = new BlockingCollection<LoadedImage>(new ConcurrentQueue<LoadedImage>(), capacity);
        var processed = new BlockingCollection<Processed>(new ConcurrentQueue<Processed>(), Math.Max(8, workers * 4));
        var failuresByRoi = new ConcurrentDictionary<string, int>();

        int done = 0, passed = 0, failed = 0, errors = 0;
        var sw = Stopwatch.StartNew();
        int previousCvThreads = Cv2.GetNumThreads();
        Cv2.SetNumThreads(1);

        string? csvPath = null;
        string? ngFolder = null;
        if (!string.IsNullOrWhiteSpace(_options.OutputFolder))
        {
            Directory.CreateDirectory(_options.OutputFolder);
            csvPath = Path.Combine(_options.OutputFolder, $"resultados_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            if (_options.SaveFailImages)
            {
                ngFolder = Path.Combine(_options.OutputFolder, "NG");
                Directory.CreateDirectory(ngFolder);
            }
        }

        var overlayMode = ngFolder is not null ? OverlayMode.SmallOnFail : OverlayMode.None;

        // --- Etapa 1: cargadores ---
        var loaderTasks = Enumerable.Range(0, loaders).Select(_ => Task.Factory.StartNew(() =>
        {
            foreach (var path in paths.GetConsumingEnumerable())
            {
                if (ct.IsCancellationRequested) break;
                LoadedImage item;
                try { item = new LoadedImage(path, ImageIO.Read(path), null); }
                catch (Exception ex) { item = new LoadedImage(path, null, ex.Message); }
                try { images.Add(item, ct); }
                catch (OperationCanceledException) { item.Image?.Dispose(); break; }
            }
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        var loadersDone = Task.WhenAll(loaderTasks).ContinueWith(_ => images.CompleteAdding(), TaskScheduler.Default);

        // --- Etapa 2: inspectores ---
        var workerTasks = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
        {
            foreach (var item in images.GetConsumingEnumerable())
            {
                using var img = item.Image;
                if (ct.IsCancellationRequested) continue; // drenar y liberar memoria
                Processed p;
                if (img is null)
                {
                    p = new Processed(new InspectionResult
                    {
                        FilePath = item.Path, Status = InspectionStatus.Error, Error = item.Error
                    }, null);
                }
                else
                {
                    var output = _engine.Inspect(img, item.Path, overlayMode);
                    p = new Processed(output.Result, output.Overlay);
                }
                try { processed.Add(p, CancellationToken.None); }
                catch { p.Overlay?.Dispose(); }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        var workersDone = Task.WhenAll(workerTasks).ContinueWith(_ => processed.CompleteAdding(), TaskScheduler.Default);

        // --- Etapa 3: escritor único ---
        var writerTask = Task.Factory.StartNew(() =>
        {
            using var csv = csvPath is not null ? new ResultCsvWriter(csvPath) : null;
            long lastReport = 0;
            foreach (var p in processed.GetConsumingEnumerable())
            {
                var r = p.Result;
                switch (r.Status)
                {
                    case InspectionStatus.Pass: Interlocked.Increment(ref passed); break;
                    case InspectionStatus.Fail: Interlocked.Increment(ref failed); break;
                    default: Interlocked.Increment(ref errors); break;
                }
                foreach (var fr in r.FailedRois)
                    failuresByRoi.AddOrUpdate(fr.RoiName, 1, (_, c) => c + 1);
                if (!r.Registration.Success && r.Status != InspectionStatus.Error)
                    failuresByRoi.AddOrUpdate("(registro)", 1, (_, c) => c + 1);

                csv?.Write(r);
                if (p.Overlay is not null)
                {
                    try
                    {
                        if (ngFolder is not null)
                            ImageIO.Write(Path.Combine(ngFolder, Path.GetFileNameWithoutExtension(r.FilePath) + "_NG.jpg"), p.Overlay);
                    }
                    catch { /* no detener el lote por un fallo al guardar */ }
                    finally { p.Overlay.Dispose(); }
                }

                Results.Enqueue(r);
                int n = Interlocked.Increment(ref done);
                long now = sw.ElapsedMilliseconds;
                if (progress is not null && (now - lastReport > 200 || n == files.Count))
                {
                    lastReport = now;
                    progress.Report(new BatchProgress(files.Count, n, passed, failed, errors,
                        n / Math.Max(0.001, sw.Elapsed.TotalSeconds), sw.Elapsed));
                }
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        try
        {
            await Task.WhenAll(loadersDone, workersDone, writerTask).ConfigureAwait(false);
        }
        finally
        {
            Cv2.SetNumThreads(previousCvThreads);
            paths.Dispose(); images.Dispose(); processed.Dispose();
        }

        return new BatchSummary
        {
            Total = files.Count, Passed = passed, Failed = failed, Errors = errors, Elapsed = sw.Elapsed,
            Cancelled = ct.IsCancellationRequested,
            FailuresByRoi = new Dictionary<string, int>(failuresByRoi), CsvPath = csvPath
        };
    }
}
