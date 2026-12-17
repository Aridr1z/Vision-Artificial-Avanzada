using Argos.Vision.Models;
using OpenCvSharp;

namespace Argos.SelfTest;

[Flags]
public enum Defect
{
    None = 0,
    LineGap = 1,
    LineThinBreak = 2,
    DotSmall = 4,
    ScrewMissing = 8,
    ComponentMissing = 16,
    IcReversed = 32,
    LedWrongColor = 64,
    ForeignObject = 128
}

public sealed record Variant(string Name, Defect Defects, double Dx = 0, double Dy = 0, double AngleDeg = 0,
    double Gain = 1, double Gamma = 1, bool Gradient = false, bool GlareOnPallet = false, bool GlareOnLine = false,
    double Blur = 0, bool ExpectPass = true);

/// <summary>Genera una placa sintética (PCB sobre palet de aluminio) con pasta térmica y tornillos.</summary>
public static class SyntheticBoard
{
    public const int W = 1600, H = 1200;
    static readonly Rect Board = new(200, 150, 1200, 900);
    static readonly Point[] LinePath = { new(350, 750), new(850, 750), new(850, 900) };
    static readonly Point[] Dots = { new(1000, 760), new(1110, 760), new(1220, 760) };
    static readonly Rect FixedZone = new(950, 380, 380, 280); // componentes fijos
    static readonly Point[] Screws = { new(250, 200), new(1350, 200), new(250, 1000), new(1350, 1000) };

    public static Mat Render(Variant v, int seed = 7)
    {
        var rnd = new Random(seed);
        var img = new Mat(H, W, MatType.CV_8UC3);

        // Palet de aluminio: degradado + rayas de mecanizado.
        for (int y = 0; y < H; y++)
        {
            byte g = (byte)(115 + 50.0 * y / H);
            img.Row(y).SetTo(new Scalar(g, g, g + 4));
        }
        for (int i = 0; i < 80; i++)
        {
            int y = rnd.Next(H);
            Cv2.Line(img, new Point(0, y), new Point(W, y + rnd.Next(-6, 6)), Scalar.All(140 + rnd.Next(40)), 1);
        }

        // PCB
        Cv2.Rectangle(img, Board, new Scalar(35, 105, 30), -1);
        var free = new Rect(310, 690, 1000, 280); // zona reservada para pasta
        for (int i = 0; i < 220; i++)
        {
            var r = new Rect(Board.X + rnd.Next(10, Board.Width - 80), Board.Y + rnd.Next(10, Board.Height - 60),
                rnd.Next(12, 70), rnd.Next(8, 50));
            if ((r & free).Width > 0 || (r & FixedZone).Width > 0 || Screws.Any(s => r.Contains(s) || Dist(s, Center(r)) < 60)) continue;
            int kind = rnd.Next(4);
            var color = kind switch
            {
                0 => new Scalar(25, 25, 25),          // IC
                1 => new Scalar(60, 150, 190),        // pad de cobre
                2 => new Scalar(200, 200, 205),       // serigrafía
                _ => new Scalar(70, 60, 50)
            };
            Cv2.Rectangle(img, r, color, kind == 2 ? 2 : -1);
            if (kind == 0)
                Cv2.PutText(img, "U" + rnd.Next(99), new Point(r.X + 2, r.Y + r.Height / 2 + 4),
                    HersheyFonts.HersheyPlain, 0.8, Scalar.All(200), 1);
        }
        for (int i = 0; i < 25; i++)
        {
            var p = new Point(Board.X + rnd.Next(20, 1100), Board.Y + rnd.Next(20, 500));
            string txt = $"R{rnd.Next(300)}";
            if (new Rect(p.X - 5, p.Y - 20, 60, 30).IntersectsWith(FixedZone)) continue;
            Cv2.PutText(img, txt, p, HersheyFonts.HersheySimplex, 0.5, new Scalar(210, 210, 210), 1);
        }

        DrawComponents(img, v.Defects);

        // Tornillos
        for (int i = 0; i < Screws.Length; i++)
        {
            var s = Screws[i];
            if (i == 1 && v.Defects.HasFlag(Defect.ScrewMissing))
            {
                Cv2.Circle(img, s, 14, new Scalar(60, 150, 190), -1); // pad sin tornillo
                Cv2.Circle(img, s, 7, Scalar.All(15), -1);           // agujero
                continue;
            }
            Cv2.Circle(img, s, 22, Scalar.All(185), -1);
            Cv2.Circle(img, s, 22, Scalar.All(90), 2);
            Cv2.Circle(img, s, 15, Scalar.All(150), 2);
            Cv2.Line(img, new Point(s.X - 12, s.Y), new Point(s.X + 12, s.Y), Scalar.All(40), 4);
            Cv2.Line(img, new Point(s.X, s.Y - 12), new Point(s.X, s.Y + 12), Scalar.All(40), 4);
        }

        // Pasta térmica
        var paste = new Scalar(205, 205, 200);
        Cv2.Polylines(img, new[] { LinePath }, false, paste, 10, LineTypes.AntiAlias);
        if (v.Defects.HasFlag(Defect.LineGap))
            Cv2.Rectangle(img, new Rect(594, 740, 14, 20), new Scalar(35, 105, 30), -1);
        if (v.Defects.HasFlag(Defect.LineThinBreak))
            Cv2.Rectangle(img, new Rect(845, 820, 12, 3), new Scalar(35, 105, 30), -1);
        for (int i = 0; i < Dots.Length; i++)
        {
            int r = i == 1 && v.Defects.HasFlag(Defect.DotSmall) ? 9 : 18;
            Cv2.Circle(img, Dots[i], r, paste, -1, LineTypes.AntiAlias);
        }

        // Movimiento de la placa (rotación + traslación)
        if (v.Dx != 0 || v.Dy != 0 || v.AngleDeg != 0)
        {
            using var m = Cv2.GetRotationMatrix2D(new Point2f(W / 2f, H / 2f), v.AngleDeg, 1.0);
            m.Set(0, 2, m.At<double>(0, 2) + v.Dx);
            m.Set(1, 2, m.At<double>(1, 2) + v.Dy);
            Cv2.WarpAffine(img, img, m, img.Size(), InterpolationFlags.Linear, BorderTypes.Replicate);
        }

        // Iluminación
        using (var f = new Mat())
        {
            img.ConvertTo(f, MatType.CV_32FC3, 1 / 255.0);
            if (v.Gamma != 1) Cv2.Pow(f, v.Gamma, f);
            if (v.Gradient)
            {
                using var ramp = new Mat(H, W, MatType.CV_32FC3);
                for (int x = 0; x < W; x++)
                {
                    float k = (float)(0.72 + 0.45 * x / W);
                    ramp.Col(x).SetTo(new Scalar(k, k, k));
                }
                Cv2.Multiply(f, ramp, f);
            }
            f.ConvertTo(img, MatType.CV_8UC3, 255.0 * v.Gain);
        }

        // Reflejos especulares
        if (v.GlareOnPallet)
            Cv2.Ellipse(img, new Point(100 + v.Dx, 600), new Size(70, 260), 10, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);
        if (v.GlareOnLine)
            Cv2.Ellipse(img, new Point(480 + v.Dx, 750 + v.Dy), new Size(40, 22), 0, 0, 360, Scalar.All(255), -1, LineTypes.AntiAlias);

        if (v.Blur > 0) Cv2.GaussianBlur(img, img, new Size(0, 0), v.Blur);
        using (var noise = new Mat(img.Size(), MatType.CV_16SC3))
        {
            Cv2.Randn(noise, Scalar.All(0), Scalar.All(3));
            using var tmp = new Mat();
            img.ConvertTo(tmp, MatType.CV_16SC3);
            Cv2.Add(tmp, noise, tmp);
            tmp.ConvertTo(img, MatType.CV_8UC3);
        }
        return img;
    }

    /// <summary>Componentes fijos: IC con marca de pin 1, electrolítico, LED rojo y conector.</summary>
    static void DrawComponents(Mat img, Defect d)
    {
        // IC U1 (130x80) con pines, punto de pin 1 y muesca
        // Se dibuja en un parche aparte para poder girarlo entero 180° (IC montado al revés).
        var area = new Rect(970, 390, 150, 100);
        using (var patch = new Mat(area.Height, area.Width, MatType.CV_8UC3, new Scalar(35, 105, 30)))
        {
            var ic = new Rect(10, 10, 130, 80);
            for (int i = 0; i < 8; i++)
            {
                Cv2.Rectangle(patch, new Rect(ic.X + 8 + i * 15, ic.Y - 8, 7, 8), Scalar.All(180), -1);
                Cv2.Rectangle(patch, new Rect(ic.X + 8 + i * 15, ic.Bottom, 7, 8), Scalar.All(180), -1);
            }
            Cv2.Rectangle(patch, ic, Scalar.All(25), -1);
            Cv2.Circle(patch, new Point(ic.X + 13, ic.Y + 13), 6, Scalar.All(220), -1);   // pin 1
            Cv2.Circle(patch, new Point(ic.X, ic.Y + 40), 10, new Scalar(35, 105, 30), -1); // muesca
            Cv2.PutText(patch, "ARG1", new Point(ic.X + 38, ic.Y + 48), HersheyFonts.HersheySimplex, 0.6, Scalar.All(200), 1);
            if (d.HasFlag(Defect.IcReversed)) Cv2.Rotate(patch, patch, RotateFlags.Rotate180);
            patch.CopyTo(new Mat(img, area));
        }

        // Electrolítico C1 con franja de polaridad
        var c1 = new Point(1220, 440);
        Cv2.Circle(img, c1, 28, new Scalar(120, 45, 20), -1);
        Cv2.Ellipse(img, c1, new Size(28, 28), 0, 150, 210, Scalar.All(200), -1);
        Cv2.Circle(img, c1, 28, Scalar.All(60), 2);

        // LED1
        Cv2.Rectangle(img, new Rect(1240, 520, 36, 22), Scalar.All(220), -1);
        Cv2.Rectangle(img, new Rect(1246, 524, 24, 14),
            d.HasFlag(Defect.LedWrongColor) ? new Scalar(40, 200, 40) : new Scalar(30, 30, 220), -1);

        // Conector J1
        var j1 = new Rect(980, 540, 140, 45);
        if (d.HasFlag(Defect.ComponentMissing))
        {
            for (int i = 0; i < 6; i++)
                Cv2.Circle(img, new Point(j1.X + 15 + i * 22, j1.Y + 22), 7, new Scalar(60, 150, 190), -1);
        }
        else
        {
            Cv2.Rectangle(img, j1, Scalar.All(230), -1);
            Cv2.Rectangle(img, j1, Scalar.All(120), 2);
            for (int i = 0; i < 6; i++)
                Cv2.Rectangle(img, new Rect(j1.X + 10 + i * 22, j1.Y + 15, 10, 14), Scalar.All(20), -1);
        }

        // Objeto extraño (trozo de cable) en zona libre
        if (d.HasFlag(Defect.ForeignObject))
            Cv2.Line(img, new Point(1170, 610), new Point(1210, 635), Scalar.All(20), 3, LineTypes.AntiAlias);
    }

    public static Recipe CreateRecipe(string goldenPath)
    {
        var r = new Recipe { Name = "Placa sintética", GoldenImagePath = goldenPath };
        r.Rois.Add(Make("Placa", RoiShape.Rectangle, RoiType.RegistrationArea,
            new(Board.X, Board.Y), new(Board.Right, Board.Bottom)));
        r.Rois.Add(Make("Linea_L", RoiShape.Polygon, RoiType.PasteLine,
            new(330, 730), new(870, 730), new(870, 920), new(830, 920), new(830, 770), new(330, 770)));
        r.Rois.Add(Make("Punto_1", RoiShape.Circle, RoiType.PasteDot, new(Dots[0].X, Dots[0].Y), new(Dots[0].X + 32, Dots[0].Y)));
        r.Rois.Add(Make("Punto_2", RoiShape.Ellipse, RoiType.PasteDot,
            new(Dots[1].X - 34, Dots[1].Y - 30), new(Dots[1].X + 34, Dots[1].Y + 30)));
        r.Rois.Add(Make("Punto_3", RoiShape.Rectangle, RoiType.PasteDot,
            new(Dots[2].X - 32, Dots[2].Y - 32), new(Dots[2].X + 32, Dots[2].Y + 32)));
        r.Rois.Add(Make("Tornillo_1", RoiShape.Circle, RoiType.Screw, new(Screws[0].X, Screws[0].Y), new(Screws[0].X + 30, Screws[0].Y)));
        r.Rois.Add(Make("Tornillo_2", RoiShape.Rectangle, RoiType.Screw,
            new(Screws[1].X - 30, Screws[1].Y - 30), new(Screws[1].X + 30, Screws[1].Y + 30)));
        r.Rois.Add(Make("Tornillo_3", RoiShape.Triangle, RoiType.Screw,
            new(Screws[2].X, Screws[2].Y - 40), new(Screws[2].X + 38, Screws[2].Y + 28), new(Screws[2].X - 38, Screws[2].Y + 28)));
        r.Rois.Add(Make("Tornillo_4", RoiShape.Circle, RoiType.Screw, new(Screws[3].X, Screws[3].Y), new(Screws[3].X + 30, Screws[3].Y)));

        var u1 = Make("U1", RoiShape.Rectangle, RoiType.Component, new(972, 388), new(1118, 492));
        ((ComponentParams)u1.Params!).CheckPolarity = true;
        r.Rois.Add(u1);
        r.Rois.Add(Make("C1", RoiShape.Circle, RoiType.Component, new(1220, 440), new(1256, 440)));
        r.Rois.Add(Make("J1", RoiShape.Rectangle, RoiType.Component, new(972, 532), new(1128, 593)));
        r.Rois.Add(Make("LED1", RoiShape.Rectangle, RoiType.Color, new(1247, 525), new(1269, 537)));
        r.Rois.Add(Make("Difer_zona", RoiShape.Polygon, RoiType.Anomaly,
            new(955, 385), new(1325, 385), new(1325, 655), new(955, 655)));
        return r;
    }

    static Roi Make(string name, RoiShape shape, RoiType type, params RoiPoint[] pts)
    {
        var roi = new Roi { Name = name, Shape = shape, Type = type };
        roi.Points.AddRange(pts);
        return roi;
    }

    static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
    static double Dist(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
