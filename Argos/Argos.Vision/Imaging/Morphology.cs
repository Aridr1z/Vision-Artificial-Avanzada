using OpenCvSharp;

namespace Argos.Vision.Imaging;

public static class Morphology
{
    /// <summary>
    /// Esqueletización Zhang-Suen. Entrada binaria (0 / ≠0), salida 0/255 de 1 px de grosor.
    /// Se ejecuta solo sobre recortes de ROI pequeños, por eso un bucle administrado es suficiente.
    /// </summary>
    public static Mat Thin(Mat binary)
    {
        int w = binary.Cols, h = binary.Rows, W = w + 2;
        var img = new byte[W * (h + 2)];
        for (int y = 0; y < h; y++)
        {
            var row = Row(binary, y);
            for (int x = 0; x < w; x++)
                if (row[x] != 0) img[(y + 1) * W + x + 1] = 1;
        }

        var remove = new List<int>(1024);
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int pass = 0; pass < 2; pass++)
            {
                remove.Clear();
                for (int y = 1; y <= h; y++)
                {
                    for (int x = 1; x <= w; x++)
                    {
                        int i = y * W + x;
                        if (img[i] == 0) continue;
                        int p2 = img[i - W], p3 = img[i - W + 1], p4 = img[i + 1], p5 = img[i + W + 1];
                        int p6 = img[i + W], p7 = img[i + W - 1], p8 = img[i - 1], p9 = img[i - W - 1];
                        int b = p2 + p3 + p4 + p5 + p6 + p7 + p8 + p9;
                        if (b < 2 || b > 6) continue;
                        int a = (p2 == 0 && p3 == 1 ? 1 : 0) + (p3 == 0 && p4 == 1 ? 1 : 0) +
                                (p4 == 0 && p5 == 1 ? 1 : 0) + (p5 == 0 && p6 == 1 ? 1 : 0) +
                                (p6 == 0 && p7 == 1 ? 1 : 0) + (p7 == 0 && p8 == 1 ? 1 : 0) +
                                (p8 == 0 && p9 == 1 ? 1 : 0) + (p9 == 0 && p2 == 1 ? 1 : 0);
                        if (a != 1) continue;
                        if (pass == 0) { if (p2 * p4 * p6 != 0 || p4 * p6 * p8 != 0) continue; }
                        else { if (p2 * p4 * p8 != 0 || p2 * p6 * p8 != 0) continue; }
                        remove.Add(i);
                    }
                }
                foreach (var i in remove) img[i] = 0;
                if (remove.Count > 0) changed = true;
            }
        }

        var dst = new Mat(h, w, MatType.CV_8UC1, Scalar.All(0));
        for (int y = 0; y < h; y++)
        {
            var row = Row(dst, y);
            for (int x = 0; x < w; x++)
                if (img[(y + 1) * W + x + 1] != 0) row[x] = 255;
        }
        return dst;
    }

    private static readonly (int dx, int dy)[] Ring = { (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1) };

    /// <summary>
    /// Quita del esqueleto las ramitas más cortas que <paramref name="minLength"/> que salen de un cruce (in-place).
    /// Las causan bultos del borde o metal pegado a la pasta y no forman parte del recorrido real.
    /// </summary>
    public static void PruneSpurs(Mat skeleton, double minLength)
    {
        int w = skeleton.Cols, h = skeleton.Rows, W = w + 2;
        var img = new bool[W * (h + 2)];
        for (int y = 0; y < h; y++)
        {
            var row = Row(skeleton, y);
            for (int x = 0; x < w; x++) img[(y + 1) * W + x + 1] = row[x] != 0;
        }
        int Neighbours(int i) { int n = 0; foreach (var (dx, dy) in Ring) if (img[i + dy * W + dx]) n++; return n; }
        int Crossings(int i)
        {
            int n = 0;
            bool prev = img[i - W - 1];
            foreach (var (dx, dy) in Ring) { bool cur = img[i + dy * W + dx]; if (cur && !prev) n++; prev = cur; }
            return n;
        }

        for (int pass = 0; pass < 50; pass++)
        {
            var spurs = new List<(List<int> path, int junction)>();
            for (int i = W; i < W * (h + 1); i++)
            {
                if (!img[i] || Crossings(i) != 1 || Neighbours(i) > 2) continue;
                var path = new List<int> { i };
                var seen = new HashSet<int> { i };
                int cur = i, junction = -1;
                while (path.Count <= minLength)
                {
                    int next = -1;
                    // Primero vecinos directos, luego diagonales: evita saltarse píxeles en los escalones.
                    for (int step = 0; step < 2 && next < 0; step++)
                        for (int k = step; k < 8; k += 2)
                        {
                            int c = cur + Ring[k].dy * W + Ring[k].dx;
                            if (img[c] && seen.Add(c)) { next = c; break; }
                        }
                    if (next < 0) break;
                    if (Crossings(next) >= 3) { junction = next; break; }
                    path.Add(next);
                    cur = next;
                }
                if (junction >= 0) spurs.Add((path, junction));
            }
            if (spurs.Count == 0) break;
            // Una rama por cruce y pasada, la más corta primero: así nunca se borra el recorrido principal.
            var used = new HashSet<int>();
            foreach (var (path, junction) in spurs.OrderBy(s => s.path.Count))
            {
                if (used.Any(u => Math.Abs(u % W - junction % W) <= 2 && Math.Abs(u / W - junction / W) <= 2)) continue;
                used.Add(junction);
                foreach (int p in path) img[p] = false;
            }
        }

        for (int y = 0; y < h; y++)
        {
            var row = Row(skeleton, y);
            for (int x = 0; x < w; x++) row[x] = img[(y + 1) * W + x + 1] ? (byte)255 : (byte)0;
        }
    }

    /// <summary>Elimina componentes conectados de área menor a minArea (in-place).</summary>
    public static void RemoveSmallBlobs(Mat binary, int minArea)
    {
        if (minArea <= 1) return;
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        int n = Cv2.ConnectedComponentsWithStats(binary, labels, stats, cents, PixelConnectivity.Connectivity8);
        if (n <= 1) return;
        var small = new bool[n];
        bool any = false;
        for (int i = 1; i < n; i++)
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Area) < minArea) { small[i] = true; any = true; }
        if (!any) return;
        int rows = binary.Rows;
        for (int y = 0; y < rows; y++)
        {
            var row = Row(binary, y);
            var lab = RowInt(labels, y);
            for (int x = 0; x < row.Length; x++)
                if (small[lab[x]]) row[x] = 0;
        }
    }

    public static Mat Ellipse(int diameter) =>
        Cv2.GetStructuringElement(MorphShapes.Ellipse, new Size(Math.Max(1, diameter), Math.Max(1, diameter)));

    public static unsafe Span<byte> Row(Mat m, int y) => new((void*)m.Ptr(y), m.Cols * m.ElemSize());
    public static unsafe Span<int> RowInt(Mat m, int y) => new((void*)m.Ptr(y), m.Cols);
}
