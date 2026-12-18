using Argos.Vision.Imaging;
using Argos.Vision.Inspection;
using Argos.Vision.Models;
using Argos.Vision.Pipeline;
using OpenCvSharp;

namespace Argos.SelfTest;

/// <summary>
/// Casos difíciles de pasta con máscara real conocida: sombra, restos metálicos y procesador reflejante.
/// Compara la detección clásica (un umbral para toda la zona) con la actual, y luego inspecciona una placa
/// buena con otra luz y una con defecto.
/// </summary>
public static class PasteChecks
{
    const int W = 900, H = 600;

    private enum Scene { Shadow, MetalBits, Cpu }

    public static bool Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        bool ok = true;
        foreach (var scene in Enum.GetValues<Scene>())
        {
            using var truth = new Mat();
            using var golden = Render(scene, seed: 1, defect: false, light: 1.0, truth);
            var roi = MakeRoi(scene);
            var classic = MakeRoi(scene);
            var cs = Seg(classic);
            cs.CorrectShadows = cs.IgnoreThinParts = false; cs.Marks.Clear();

            var (rOld, pOld, _) = Measure(golden, classic, truth, null);
            var (rNew, pNew, warn) = Measure(golden, roi, truth, Path.Combine(outDir, $"{scene}_detectado.png"));
            bool good = rNew >= 0.93 && pNew >= 0.93;

            var recipe = new Recipe { Name = scene.ToString(), Rois = { roi } };
            recipe.Registration.Method = RegistrationMethod.None;
            using var model = GoldenModel.Build(recipe, golden, InspectorFactory.CreateDefault());
            var engine = new InspectionEngine(model);
            string detail = "";
            foreach (var (defect, light, seed) in new[] { (false, 1.0, 2), (false, 0.8, 3), (false, 1.12, 4), (true, 1.0, 5), (true, 0.85, 6) })
            {
                using var dummy = new Mat();
                using var img = Render(scene, seed, defect, light, dummy);
                using var res = engine.Inspect(img, "x");
                bool pass = res.Result.Status == InspectionStatus.Pass;
                bool right = pass != defect;
                good &= right;
                detail += $"\n     {(right ? "ok" : "MAL")} {(defect ? "con defecto" : "buena      ")} luz x{light:0.00}: {res.Result.Rois.FirstOrDefault()?.Message ?? res.Result.Error}  [luz: {res.Result.Photometric}]";
                if (!right) { ImageIO.Write(Path.Combine(outDir, $"{scene}_{seed}_mal.png"), img); using var m2 = GoldenModel.Build(recipe, img, InspectorFactory.CreateDefault()); using var t2 = OverlayRenderer.DrawTeach(m2); ImageIO.Write(Path.Combine(outDir, $"{scene}_{seed}_sin_correccion.png"), t2); }
            }
            ok &= good;
            Console.WriteLine($"{(good ? "✔" : "✘")} Pasta/{scene,-10} antes: detecta {rOld:P0} (acierto {pOld:P0})  →  ahora: detecta {rNew:P0} (acierto {pNew:P0}) {warn}{detail}");
        }
        ok &= CheckSpurs();
        return ok;
    }

    /// <summary>La poda quita la ramita y conserva el recorrido en L completo.</summary>
    private static bool CheckSpurs()
    {
        using var sk = new Mat(100, 200, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Line(sk, new Point(10, 20), new Point(150, 20), Scalar.All(255));
        Cv2.Line(sk, new Point(150, 20), new Point(150, 90), Scalar.All(255));
        int path = Cv2.CountNonZero(sk);
        Cv2.Line(sk, new Point(60, 21), new Point(60, 32), Scalar.All(255));
        Morphology.PruneSpurs(sk, 15);
        int left = Cv2.CountNonZero(sk);
        bool ok = Math.Abs(left - path) <= 2;
        Console.WriteLine($"{(ok ? "✔" : "✘")} Poda de ramitas: recorrido {path} px, queda {left} px");
        return ok;
    }

    private static SegmentationParams Seg(Roi r) =>
        r.Params is PasteLineParams l ? l.Segmentation : ((PasteDotParams)r.Params!).Segmentation;

    private static (double recall, double precision, string? warning) Measure(Mat golden, Roi roi, Mat truth, string? save)
    {
        var recipe = new Recipe { Rois = { roi } };
        using var model = GoldenModel.Build(recipe, golden, InspectorFactory.CreateDefault());
        var g = model.Rois[0];
        var pm = (PasteModel)g.Model!;
        using var t = new Mat(truth, g.CropRect);
        using var tIn = new Mat();
        Cv2.BitwiseAnd(t, g.Mask, tIn);
        using var hit = new Mat();
        Cv2.BitwiseAnd(tIn, pm.PasteMask, hit);
        double h = Cv2.CountNonZero(hit);
        if (save is not null) using (var teach = OverlayRenderer.DrawTeach(model)) ImageIO.Write(save, teach);
        return (h / Math.Max(1, Cv2.CountNonZero(tIn)), h / Math.Max(1, Cv2.CountNonZero(pm.PasteMask)), g.TeachWarning);
    }

    private static Roi MakeRoi(Scene s)
    {
        Roi roi;
        if (s == Scene.Cpu)
        {
            roi = new Roi { Name = "Procesador", Shape = RoiShape.Rectangle, Type = RoiType.PasteDot };
            roi.Points.AddRange(new RoiPoint[] { new(305, 155), new(595, 445) });
            var marks = Seg(roi).Marks;
            // Pinceladas como las que daría un usuario: un par sobre la pasta y unas cuantas sobre el metal.
            foreach (var (x, y) in new[] { (430, 290), (450, 300), (470, 310), (440, 320) }) marks.Add(new PasteMark(x, y, 8, true));
            for (int x = 325; x < 580; x += 12) { marks.Add(new PasteMark(x, 185, 7, false)); marks.Add(new PasteMark(x, 420, 7, false)); }
            for (int y = 190; y < 420; y += 12) { marks.Add(new PasteMark(330, y, 7, false)); marks.Add(new PasteMark(572, y, 7, false)); }
            return roi;
        }
        roi = new Roi { Name = "Linea", Shape = RoiShape.Rectangle, Type = RoiType.PasteLine };
        roi.Points.AddRange(new RoiPoint[] { new(80, 240), new(820, 360) });
        return roi;
    }

    private static Mat Render(Scene scene, int seed, bool defect, double light, Mat truth)
    {
        var rnd = new Random(seed);
        var board = new Scalar(35, 105, 30);
        var paste = new Scalar(178, 180, 176);
        var img = new Mat(H, W, MatType.CV_8UC3, board);
        truth.Create(H, W, MatType.CV_8UC1);
        truth.SetTo(Scalar.All(0));

        // Resto de la placa (siempre igual): chips, cobre y serigrafía, para que el histograma sea realista.
        var fixedRnd = new Random(99);
        for (int i = 0; i < 160; i++)
        {
            var r = new Rect(fixedRnd.Next(0, W - 60), fixedRnd.Next(0, H - 40), fixedRnd.Next(10, 60), fixedRnd.Next(8, 40));
            var work = scene == Scene.Cpu ? new Rect(290, 140, 320, 320) : new Rect(0, 225, W, 150);
            if (r.IntersectsWith(work)) continue;
            Cv2.Rectangle(img, r, fixedRnd.Next(3) switch { 0 => Scalar.All(25), 1 => new Scalar(60, 150, 190), _ => Scalar.All(205) }, -1);
        }

        void Paste(Action<Mat, Scalar> draw) { draw(img, paste); draw(truth, Scalar.All(255)); }

        if (scene == Scene.Cpu)
        {
            // Tapa metálica cepillada con un reflejo ancho que cambia de sitio con cada imagen.
            double phase = rnd.NextDouble() * 2 * Math.PI;
            for (int x = 300; x < 600; x++)
            {
                double v = 150 + 75 * Math.Sin(phase + x / 45.0);
                Cv2.Line(img, new Point(x, 150), new Point(x, 449), new Scalar(v + 6, v, v - 4), 1);
            }
            for (int i = 0; i < 260; i++)
            {
                int x = rnd.Next(302, 596), y = rnd.Next(150, 400);
                double v = rnd.Next(60, 250);
                Cv2.Line(img, new Point(x, y), new Point(x, y + rnd.Next(15, 49)), new Scalar(v + 6, v, v - 4), 1);
            }
            paste = new Scalar(150, 153, 151);
            Paste((m, c) => Cv2.Ellipse(m, new Point(450, 300), defect ? new Size(34, 26) : new Size(80, 62), 15, 0, 360, c, -1));
        }
        else
        {
            if (scene == Scene.MetalBits)
            {
                // Pistas y rebabas brillantes, algunas tocando la pasta.
                var metal = new Scalar(235, 240, 242);
                for (int x = 130; x < 800; x += 70)
                {
                    Cv2.Line(img, new Point(x, 300), new Point(x + 14, 300 - 34), metal, 3);
                    Cv2.Line(img, new Point(x + 30, 330), new Point(x + 52, 345), metal, 4);
                }
                Cv2.Circle(img, new Point(250, 262), 6, metal, -1);
            }
            Paste((m, c) => Cv2.Polylines(m, new[] { new Point[] { new(80, 300), new(400, 296), new(820, 304) } }, false, c, 22));
            if (defect) Cv2.Rectangle(img, new Rect(560, 280, 16, 45), board, -1);
        }

        using var f = new Mat();
        img.ConvertTo(f, MatType.CV_32FC3);
        if (scene == Scene.Shadow)
        {
            // Sombra proyectada: la parte derecha recibe menos de la cuarta parte de la luz.
            using var shade = new Mat(H, W, MatType.CV_32FC3, Scalar.All(1));
            Cv2.Rectangle(shade, new Rect(470, 0, W - 470, H), Scalar.All(0.22), -1);
            Cv2.GaussianBlur(shade, shade, new Size(0, 0), 25);
            Cv2.Multiply(f, shade, f);
        }
        using var noise = new Mat(H, W, MatType.CV_32FC3);
        Cv2.Randn(noise, Scalar.All(0), Scalar.All(3));
        Cv2.ScaleAdd(f, light, noise, f);
        Cv2.GaussianBlur(f, f, new Size(0, 0), 0.8);
        f.ConvertTo(img, MatType.CV_8UC3);
        return img;
    }
}
