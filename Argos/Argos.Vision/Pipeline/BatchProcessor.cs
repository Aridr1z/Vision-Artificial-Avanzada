using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using Argos.Vision.Imaging;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Pipeline;

public sealed class BatchOptions
{
    /// <summary>
    /// Hilos de decodificación + inspección. Por defecto, todos los hilos del procesador: corren con prioridad
    /// baja, así que Windows y la interfaz siguen respondiendo.
    /// </summary>
    public int Workers { get; set; } = Environment.ProcessorCount;
    /// <summary>Hilos que leen archivos del disco (casi no usan CPU).</summary>
    public int Loaders { get; set; } = 2;
    /// <summary>Archivos comprimidos en espera como máximo: limita la RAM en un laptop.</summary>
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
///   [rutas] → Lectores (solo disco)                      → cola acotada de archivos comprimidos →
///             Trabajadores (N hilos: decodificar + inspeccionar) → cola de resultados →
///             Escritor (1 hilo: CSV, imágenes NG, estadísticas)
///
/// - La capacidad acotada aplica contrapresión: si los inspectores van lentos, los cargadores
///   esperan, y la memoria se mantiene estable aunque sean 5000 imágenes.
/// - En cola solo hay archivos comprimidos (pocos MB); cada hilo tiene como mucho una imagen decodificada.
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

    /// <summary>Archivo leído en un búfer alquilado (ArrayPool): sin basura de varios MB por imagen.</summary>
    private sealed record LoadedFile(string Path, byte[]? Buffer, int Length, string? Error)
    {
        public void Release() { if (Buffer is not null) ArrayPool<byte>.Shared.Return(Buffer); }
    }
    private sealed record Processed(InspectionResult Result, Mat? Overlay);

    private static LoadedFile ReadFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        int length = checked((int)fs.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
        try { fs.ReadExactly(buffer, 0, length); }
        catch { ArrayPool<byte>.Shared.Return(buffer); throw; }
        return new LoadedFile(path, buffer, length, null);
    }

    public async Task<BatchSummary> RunAsync(IReadOnlyList<string> files, IProgress<BatchProgress>? progress,
        CancellationToken ct)
    {
        int workers = Math.Max(1, _options.Workers);
        int loaders = Math.Max(1, _options.Loaders);
        int capacity = _options.QueueCapacity > 0 ? _options.QueueCapacity : workers * 2;

        var paths = new BlockingCollection<string>(new ConcurrentQueue<string>(files));
        paths.CompleteAdding();
        var images = new BlockingCollection<LoadedFile>(new ConcurrentQueue<LoadedFile>(), capacity);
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
                LoadedFile item;
                try { item = ReadFile(path); }
                catch (Exception ex) { item = new LoadedFile(path, null, 0, ex.Message); }
                try { images.Add(item, ct); }
                catch (OperationCanceledException) { item.Release(); break; }
            }
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        var loadersDone = Task.WhenAll(loaderTasks).ContinueWith(_ => images.CompleteAdding(), TaskScheduler.Default);

        // --- Etapa 2: inspectores ---
        var workerTasks = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(() =>
        {
            // Prioridad baja: se usa todo el procesador sin congelar la interfaz ni Windows.
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch { /* no es crítico */ }
            foreach (var item in images.GetConsumingEnumerable())
            {
                if (ct.IsCancellationRequested) { item.Release(); continue; } // drenar y liberar memoria
                Processed p;
                Mat? img = null;
                string? error = item.Error;
                try
                {
                    if (item.Buffer is not null) img = ImageIO.Decode(item.Buffer.AsSpan(0, item.Length), item.Path);
                }
                catch (Exception ex) { error = ex.Message; }
                finally { item.Release(); }
                using (img)
                {
                    if (img is null)
                    {
                        p = new Processed(new InspectionResult
                        {
                            FilePath = item.Path, Status = InspectionStatus.Error, Error = error
                        }, null);
                    }
                    else
                    {
                        var output = _engine.Inspect(img, item.Path, overlayMode);
                        p = new Processed(output.Result, output.Overlay);
                    }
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
