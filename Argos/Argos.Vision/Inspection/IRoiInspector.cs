using System.Diagnostics;
using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.Vision.Inspection;

/// <summary>Datos de la golden que recibe un inspector para "aprender" la ROI.</summary>
public sealed class RoiTeachContext
{
    public required Roi Roi { get; init; }
    /// <summary>Recorte BGR de la golden (caja de la ROI + margen).</summary>
    public required Mat Crop { get; init; }
    public required Mat Gray { get; init; }
    /// <summary>Máscara de la forma dentro del recorte (255 dentro).</summary>
    public required Mat Mask { get; init; }
    /// <summary>Caja de la ROI dentro del recorte (sin margen).</summary>
    public required Rect InnerRect { get; init; }
    /// <summary>Posición del recorte en la golden (para ubicar las marcas del usuario).</summary>
    public required Rect CropRect { get; init; }
}

/// <summary>Datos de la imagen inspeccionada, ya alineada y normalizada, para una ROI.</summary>
public sealed class RoiInspectContext
{
    public required GoldenRoi Golden { get; init; }
    /// <summary>Recorte BGR alineado a la golden y con luminancia normalizada.</summary>
    public required Mat Crop { get; init; }
    /// <summary>Píxeles saturados por reflejo (255) que no se pueden evaluar.</summary>
    public required Mat GlareMask { get; init; }

    public Roi Roi => Golden.Roi;
    public Mat Mask => Golden.Mask;

    /// <summary>Convierte un punto local del recorte a coordenadas golden.</summary>
    public RoiPoint ToGolden(double x, double y) =>
        new((float)(x + Golden.CropRect.X), (float)(y + Golden.CropRect.Y));
}

/// <summary>
/// Patrón Strategy: cada tipo de ROI tiene su algoritmo de inspección.
/// Las implementaciones deben ser sin estado (thread-safe): el modelo aprendido es inmutable
/// y se comparte entre todos los hilos del lote.
/// </summary>
public interface IRoiInspector
{
    RoiType Type { get; }
    /// <summary>Margen extra (px) que necesita alrededor de la ROI (p. ej. búsqueda del tornillo).</summary>
    int GetMargin(Roi roi);
    /// <summary>Aprende de la golden. El objeto devuelto se guarda en <see cref="GoldenRoi.Model"/>.</summary>
    object? Teach(RoiTeachContext ctx);
    RoiResult Inspect(RoiInspectContext ctx);
}

/// <summary>
/// Patrón Template Method: el esqueleto común (validación, tiempos, captura de errores)
/// está aquí y cada inspector solo implementa los pasos específicos.
/// </summary>
public abstract class RoiInspectorBase<TParams, TModel> : IRoiInspector
    where TParams : InspectionParams
    where TModel : class
{
    public abstract RoiType Type { get; }

    public virtual int GetMargin(Roi roi) => 2;

    public object? Teach(RoiTeachContext ctx) => TeachCore(ctx, GetParams(ctx.Roi));

    public RoiResult Inspect(RoiInspectContext ctx)
    {
        var sw = Stopwatch.StartNew();
        var result = new RoiResult { RoiName = ctx.Roi.Name, Type = Type };
        try
        {
            if (ctx.Golden.Model is not TModel model)
            {
                result.Pass = false;
                result.Message = "ROI sin modelo golden (revisar enseñanza)";
            }
            else
            {
                InspectCore(ctx, GetParams(ctx.Roi), model, result);
            }
        }
        catch (Exception ex)
        {
            result.Pass = false;
            result.Message = "Error: " + ex.Message;
        }
        result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    protected abstract TModel TeachCore(RoiTeachContext ctx, TParams p);
    protected abstract void InspectCore(RoiInspectContext ctx, TParams p, TModel model, RoiResult result);

    private static TParams GetParams(Roi roi) =>
        roi.Params as TParams ?? throw new InvalidOperationException($"Parámetros inválidos para la ROI '{roi.Name}'.");
}

/// <summary>Patrón Factory (+ registro): resuelve el inspector según el tipo de ROI.</summary>
public sealed class InspectorFactory
{
    private readonly Dictionary<RoiType, IRoiInspector> _inspectors = new();

    public static InspectorFactory CreateDefault()
    {
        var f = new InspectorFactory();
        f.Register(new PasteLineInspector());
        f.Register(new PasteDotInspector());
        f.Register(new ScrewInspector());
        f.Register(new ComponentInspector());
        f.Register(new AnomalyInspector());
        f.Register(new ColorInspector());
        return f;
    }

    /// <summary>Permite añadir nuevos tipos de inspección sin tocar el motor (abierto/cerrado).</summary>
    public void Register(IRoiInspector inspector) => _inspectors[inspector.Type] = inspector;

    public IRoiInspector? Get(RoiType type) => _inspectors.GetValueOrDefault(type);
}
