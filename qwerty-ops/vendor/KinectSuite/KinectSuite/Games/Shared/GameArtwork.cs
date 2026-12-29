using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace KinectSuite.Games.Shared
{
    /// <summary>
    /// Draws each game's "box art" as pure vector shapes (no bundled image files, matching
    /// the rest of the suite's asset-free approach). Every scene is laid out from the
    /// canvas size it is given, so the same artwork works at any menu size or DPI.
    /// </summary>
    public static class GameArtwork
    {
        /// <summary>Clears <paramref name="canvas"/> and draws the cover scene selected by
        /// <see cref="GameMenuTheme.ArtworkKey"/>.</summary>
        public static void Build(Canvas canvas, GameMenuTheme theme, double w, double h)
        {
            // NaN/Infinity fail every "<= 1" style comparison, so they have to be rejected
            // explicitly: an unlaid-out canvas reports NaN Width/Height, and letting that
            // through reached the shapes as "'NaN' is not a valid value for property 'X1'".
            if (canvas == null || theme == null) return;
            if (!(w > 1) || !(h > 1) || double.IsInfinity(w) || double.IsInfinity(h)) return;
            canvas.Children.Clear();

            var gradient = new LinearGradientBrush(theme.BackdropFrom, theme.BackdropTo, new Point(0, 0), new Point(1, 1));
            gradient.Freeze();
            Rect(canvas, 0, 0, w, h, gradient);

            switch ((theme.ArtworkKey ?? string.Empty).ToLowerInvariant())
            {
                case "fruitninja": DrawFruitNinja(canvas, w, h); break;
                case "flappybird": DrawFlappyBird(canvas, w, h); break;
                case "dangersurf": DrawDangerSurf(canvas, w, h); break;
                case "balloonpop": DrawBalloonPop(canvas, w, h); break;
                case "spaceblaster": DrawSpaceBlaster(canvas, w, h); break;
                case "whackamole": DrawWhackAMole(canvas, w, h); break;
                case "simonsays": DrawSimonSays(canvas, w, h); break;
            }

            DrawGlow(canvas, theme, w, h);
        }

        // --- shape helpers -------------------------------------------------------------

        private static Brush Solid(byte r, byte g, byte b, byte a = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static void Add(Canvas canvas, UIElement element) => canvas.Children.Add(element);

        /// <summary>Every coordinate a scene computes runs through this before it reaches a
        /// shape: WPF throws for NaN/Infinity, and one bad input would abort the whole menu.
        /// </summary>
        private static double Safe(double value) =>
            double.IsNaN(value) || double.IsInfinity(value) ? 0 : value;

        private static void Ellipse(Canvas canvas, double cx, double cy, double rx, double ry, Brush fill, Brush stroke = null, double thickness = 0)
        {
            cx = Safe(cx); cy = Safe(cy); rx = Safe(rx); ry = Safe(ry); thickness = Safe(thickness);

            // Fully qualified: this class also declares a helper *method* called Ellipse.
            var shape = new System.Windows.Shapes.Ellipse
            {
                Width = Math.Max(1, rx * 2),
                Height = Math.Max(1, ry * 2),
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = thickness,
            };
            Canvas.SetLeft(shape, cx - rx);
            Canvas.SetTop(shape, cy - ry);
            Add(canvas, shape);
        }

        private static void Rect(Canvas canvas, double x, double y, double w, double h, Brush fill, double radius = 0, double rotateDeg = 0)
        {
            x = Safe(x); y = Safe(y); w = Safe(w); h = Safe(h); radius = Safe(radius); rotateDeg = Safe(rotateDeg);

            var shape = new Rectangle { Width = Math.Max(1, w), Height = Math.Max(1, h), Fill = fill, RadiusX = radius, RadiusY = radius };
            if (rotateDeg != 0) shape.RenderTransform = new RotateTransform(rotateDeg, w / 2, h / 2);
            Canvas.SetLeft(shape, x);
            Canvas.SetTop(shape, y);
            Add(canvas, shape);
        }

        private static void Polygon(Canvas canvas, Brush fill, params double[] xy)
        {
            var points = new PointCollection();
            for (int i = 0; i + 1 < xy.Length; i += 2) points.Add(new Point(Safe(xy[i]), Safe(xy[i + 1])));
            Add(canvas, new System.Windows.Shapes.Polygon { Fill = fill, Points = points });
        }

        private static void Line(Canvas canvas, double x1, double y1, double x2, double y2, Brush stroke, double thickness, double opacity = 1)
        {
            Add(canvas, new System.Windows.Shapes.Line
            {
                X1 = Safe(x1), Y1 = Safe(y1), X2 = Safe(x2), Y2 = Safe(y2),
                Stroke = stroke, StrokeThickness = Safe(thickness), Opacity = Safe(opacity),
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            });
        }

        /// <summary>Soft accent vignette applied over every cover so the whole suite's
        /// menus feel like one family regardless of each game's own palette.</summary>
        private static void DrawGlow(Canvas canvas, GameMenuTheme theme, double w, double h)
        {
            var glow = new RadialGradientBrush
            {
                GradientOrigin = new Point(0.5, 0.5),
                Center = new Point(0.5, 0.5),
                RadiusX = 0.75,
                RadiusY = 0.75,
            };
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(80, theme.Accent.R, theme.Accent.G, theme.Accent.B), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
            glow.Freeze();

            Rect(canvas, 0, 0, w, h, glow);
        }

        // --- fruit ninja ---------------------------------------------------------------

        private static void DrawFruitNinja(Canvas canvas, double w, double h)
        {
            // Banana capsule behind the melon.
            Rect(canvas, w * 0.58, h * 0.14, w * 0.15, h * 0.30, Solid(0xF5, 0xD0, 0x4A), h * 0.06, 38);

            // Whole watermelon, cut open in place.
            double cx = w * 0.36, cy = h * 0.62, r = h * 0.30;
            Ellipse(canvas, cx, cy, r, r, Solid(0x2E, 0x7D, 0x32), Solid(0x14, 0x3A, 0x18), 3);
            Ellipse(canvas, cx, cy, r * 0.84, r * 0.84, Solid(0xE8, 0x43, 0x4C));
            Ellipse(canvas, cx, cy, r * 0.70, r * 0.70, Solid(0xFB, 0x6C, 0x74));

            Brush seed = Solid(0x33, 0x18, 0x14);
            Ellipse(canvas, cx - r * 0.34, cy - r * 0.26, r * 0.07, r * 0.10, seed);
            Ellipse(canvas, cx + r * 0.30, cy - r * 0.34, r * 0.07, r * 0.10, seed);
            Ellipse(canvas, cx - r * 0.20, cy + r * 0.32, r * 0.07, r * 0.10, seed);
            Ellipse(canvas, cx + r * 0.36, cy + r * 0.20, r * 0.07, r * 0.10, seed);
            Ellipse(canvas, cx + r * 0.02, cy + r * 0.04, r * 0.07, r * 0.10, seed);

            // Two bombs with lit fuses - the things you must not slice.
            DrawBomb(canvas, w * 0.76, h * 0.70, h * 0.085);
            DrawBomb(canvas, w * 0.87, h * 0.34, h * 0.065);

            // Hand-swipe blade trail.
            Line(canvas, w * 0.10, h * 0.80, w * 0.90, h * 0.14, Solid(0xFF, 0xFF, 0xFF), 9, 0.90);
            Line(canvas, w * 0.18, h * 0.88, w * 0.82, h * 0.24, Solid(0xFF, 0xFF, 0xFF), 3, 0.50);
        }

        private static void DrawBomb(Canvas canvas, double cx, double cy, double r)
        {
            Ellipse(canvas, cx, cy, r, r, Solid(0x14, 0x16, 0x1C), Solid(0x3A, 0x3F, 0x4A), 2);
            Ellipse(canvas, cx - r * 0.32, cy - r * 0.36, r * 0.20, r * 0.12, Solid(0x9A, 0xA2, 0xB0, 0xC0));
            Line(canvas, cx + r * 0.30, cy - r * 0.78, cx + r * 0.80, cy - r * 1.34, Solid(0xC8, 0x8B, 0x3E), 3);
            Ellipse(canvas, cx + r * 0.88, cy - r * 1.44, r * 0.16, r * 0.20, Solid(0xFF, 0xC1, 0x07, 0xEE));
        }

        // --- flappy bird ---------------------------------------------------------------

        private static void DrawFlappyBird(Canvas canvas, double w, double h)
        {
            // Sun with a soft halo.
            Ellipse(canvas, w * 0.80, h * 0.20, h * 0.16, h * 0.16, Solid(0xFF, 0xD4, 0x3B, 0x30));
            Ellipse(canvas, w * 0.80, h * 0.20, h * 0.09, h * 0.09, Solid(0xFF, 0xD4, 0x3B));

            // Clouds.
            DrawCloud(canvas, w * 0.16, h * 0.18, h * 0.07);
            DrawCloud(canvas, w * 0.52, h * 0.10, h * 0.055);
            DrawCloud(canvas, w * 0.90, h * 0.46, h * 0.05);

            // Pipe pair to fly through.
            DrawPipe(canvas, w * 0.60, 0, h * 0.40, h);
            DrawPipe(canvas, w * 0.60, h * 0.62, h * 0.38, h);

            // The bird: body, wing, beak and eye.
            double bx = w * 0.33, by = h * 0.52, br = h * 0.075;
            Ellipse(canvas, bx, by, br, br, Solid(0xFF, 0xD1, 0x3B), Solid(0xB8, 0x86, 0x00), 2);
            Ellipse(canvas, bx - br * 0.35, by + br * 0.25, br * 0.45, br * 0.32, Solid(0xFF, 0xFF, 0xFF, 0xDD));
            Polygon(canvas, Solid(0xF9, 0x73, 0x16), bx + br * 0.80, by - br * 0.20, bx + br * 1.60, by + br * 0.05, bx + br * 0.80, by + br * 0.30);
            Ellipse(canvas, bx + br * 0.35, by - br * 0.35, br * 0.26, br * 0.26, Solid(0xFF, 0xFF, 0xFF));
            Ellipse(canvas, bx + br * 0.42, by - br * 0.33, br * 0.12, br * 0.12, Solid(0x1B, 0x1B, 0x1B));

            // Vertical guide showing the hop/flap motion the game listens for.
            Line(canvas, w * 0.12, h * 0.86, w * 0.12, h * 0.62, Solid(0xFF, 0xFF, 0xFF), 3, 0.35);
            Polygon(canvas, Solid(0xFF, 0xFF, 0xFF, 0x88), w * 0.12, h * 0.56, w * 0.12 - h * 0.025, h * 0.63, w * 0.12 + h * 0.025, h * 0.63);
        }

        private static void DrawCloud(Canvas canvas, double cx, double cy, double r)
        {
            Brush fill = Solid(0xFF, 0xFF, 0xFF, 0xD8);
            Ellipse(canvas, cx, cy, r, r * 0.72, fill);
            Ellipse(canvas, cx - r * 0.75, cy + r * 0.18, r * 0.65, r * 0.52, fill);
            Ellipse(canvas, cx + r * 0.78, cy + r * 0.20, r * 0.60, r * 0.48, fill);
        }

        private static void DrawPipe(Canvas canvas, double x, double top, double height, double h)
        {
            Brush body = Solid(0x43, 0xA0, 0x47);
            Brush edge = Solid(0x2E, 0x7D, 0x32);
            Brush lip = Solid(0x60, 0xBD, 0x64);
            double w = h * 0.16;

            Rect(canvas, x, top, w, height, body, h * 0.01);
            // The lip always sits on the gap-facing end of the pipe.
            double lipY = top <= 0.001 ? top + height - h * 0.045 : top;
            Rect(canvas, x - w * 0.06, lipY, w * 1.12, h * 0.045, lip, h * 0.008);
            Rect(canvas, x, top, w * 0.20, height, edge, 0, 0);
        }

        // --- danger surf ---------------------------------------------------------------

        private static void DrawDangerSurf(Canvas canvas, double w, double h)
        {
            // Ocean bands, drawn back to front.
            DrawWaveBand(canvas, w, h, h * 0.62, h * 0.035, 1.5, Solid(0x4A, 0x2F, 0x7A, 0x88));
            DrawWaveBand(canvas, w, h, h * 0.74, h * 0.030, 2.0, Solid(0x39, 0x24, 0x63, 0xCC));
            DrawWaveBand(canvas, w, h, h * 0.88, h * 0.025, 2.5, Solid(0x27, 0x18, 0x47));

            // Three travel lanes.
            DrawLane(canvas, w, h, 0.22, 0.13);
            DrawLane(canvas, w, h, 0.50, 0.13);
            DrawLane(canvas, w, h, 0.78, 0.13);

            // Obstacles: a low hurdle to jump and a beam to duck under.
            Rect(canvas, w * 0.55, h * 0.44, w * 0.20, h * 0.05, Solid(0xD9, 0x3B, 0x3B), h * 0.008);
            Line(canvas, w * 0.58, h * 0.49, w * 0.58, h * 0.62, Solid(0x8E, 0x24, 0x24), 4);
            Line(canvas, w * 0.72, h * 0.49, w * 0.72, h * 0.62, Solid(0x8E, 0x24, 0x24), 4);
            Rect(canvas, w * 0.80, h * 0.20, w * 0.18, h * 0.055, Solid(0xB3, 0x2E, 0x4F), h * 0.008);

            // Surfer, mid-carve.
            double bx = w * 0.30, by = h * 0.80;
            Rect(canvas, bx - w * 0.16, by, w * 0.32, h * 0.045, Solid(0xFF, 0xE0, 0x8A), h * 0.02, -8);
            Brush skin = Solid(0xF3, 0xC6, 0x9C);
            Brush suit = Solid(0x2A, 0xE0, 0xD0);
            Line(canvas, bx - w * 0.04, by, bx - w * 0.02, by - h * 0.12, suit, 8);
            Line(canvas, bx + w * 0.05, by, bx + w * 0.03, by - h * 0.12, suit, 8);
            Line(canvas, bx, by - h * 0.12, bx, by - h * 0.26, suit, 10);
            Line(canvas, bx - w * 0.08, by - h * 0.22, bx + w * 0.09, by - h * 0.18, skin, 6);
            Ellipse(canvas, bx + w * 0.01, by - h * 0.31, h * 0.035, h * 0.035, skin);
        }

        private static void DrawWaveBand(Canvas canvas, double w, double h, double baseY, double amplitude, double waves, Brush fill)
        {
            var points = new PointCollection();
            const int steps = 48;
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps;
                points.Add(new Point(t * w, baseY + Math.Sin(t * waves * 2 * Math.PI) * amplitude));
            }
            points.Add(new Point(w, h));
            points.Add(new Point(0, h));
            Add(canvas, new System.Windows.Shapes.Polygon { Fill = fill, Points = points });
        }

        private static void DrawLane(Canvas canvas, double w, double h, double centre, double halfWidth)
        {
            Rect(canvas, w * (centre - halfWidth), h * 0.10, w * halfWidth * 2, h * 0.78, Solid(0xFF, 0xFF, 0xFF, 0x18), h * 0.02);
            for (int i = 0; i < 4; i++)
            {
                Rect(canvas, w * (centre - halfWidth), h * (0.16 + i * 0.18), w * halfWidth * 2, h * 0.06, Solid(0xFF, 0xFF, 0xFF, 0x2A));
            }
        }

        // --- balloon pop ---------------------------------------------------------------

        private static void DrawBalloonPop(Canvas canvas, double w, double h)
        {
            // A drifting bunch, deliberately overlapping so it reads as a crowd.
            DrawBalloon(canvas, w * 0.26, h * 0.34, h * 0.13, Solid(0xE8, 0x43, 0x4C));
            DrawBalloon(canvas, w * 0.48, h * 0.24, h * 0.10, Solid(0xFF, 0xB3, 0x00));
            DrawBalloon(canvas, w * 0.70, h * 0.38, h * 0.115, Solid(0x2A, 0xE0, 0xD0));
            DrawBalloon(canvas, w * 0.36, h * 0.66, h * 0.09, Solid(0xF4, 0x7F, 0xC4));
            DrawBalloon(canvas, w * 0.62, h * 0.72, h * 0.105, Solid(0x9C, 0xE0, 0x3A));

            // Pop sparkles where hands have already been.
            DrawSparkle(canvas, w * 0.14, h * 0.62, h * 0.05);
            DrawSparkle(canvas, w * 0.86, h * 0.22, h * 0.065);
            DrawSparkle(canvas, w * 0.52, h * 0.86, h * 0.04);
            DrawSparkle(canvas, w * 0.88, h * 0.62, h * 0.035);
        }

        private static void DrawBalloon(Canvas canvas, double cx, double cy, double r, Brush fill)
        {
            Ellipse(canvas, cx, cy, r, r * 1.20, fill);
            Ellipse(canvas, cx - r * 0.35, cy - r * 0.45, r * 0.22, r * 0.30, Solid(0xFF, 0xFF, 0xFF, 0x66));
            Polygon(canvas, fill, cx - r * 0.16, cy + r * 1.16, cx + r * 0.16, cy + r * 1.16, cx, cy + r * 1.42);
            Line(canvas, cx, cy + r * 1.42, cx + r * 0.35, cy + r * 2.60, Solid(0xFF, 0xFF, 0xFF, 0x66), 2);
        }

        private static void DrawSparkle(Canvas canvas, double cx, double cy, double r)
        {
            Polygon(canvas, Solid(0xFF, 0xFF, 0xFF, 0xE6),
                cx, cy - r,
                cx + r * 0.22, cy - r * 0.22,
                cx + r, cy,
                cx + r * 0.22, cy + r * 0.22,
                cx, cy + r,
                cx - r * 0.22, cy + r * 0.22,
                cx - r, cy,
                cx - r * 0.22, cy - r * 0.22);
        }

        // --- space blaster -------------------------------------------------------------

        private static void DrawSpaceBlaster(Canvas canvas, double w, double h)
        {
            // Deterministic starfield (same stars every launch, so the cover is stable).
            for (int i = 0; i < 34; i++)
            {
                double starX = Rnd(i * 3 + 1) * w;
                double starY = Rnd(i * 3 + 2) * h * 0.86;
                double starR = 1.0 + Rnd(i * 3 + 3) * 1.8;
                Ellipse(canvas, starX, starY, starR, starR, Solid(0xFF, 0xFF, 0xFF, (byte)(120 + Rnd(i + 91) * 135)));
            }

            // Asteroids drifting down the screen.
            DrawAsteroid(canvas, w * 0.26, h * 0.30, h * 0.11);
            DrawAsteroid(canvas, w * 0.72, h * 0.18, h * 0.07);
            DrawAsteroid(canvas, w * 0.62, h * 0.56, h * 0.14);

            // Player shots climbing toward them.
            Rect(canvas, w * 0.46, h * 0.46, w * 0.014, h * 0.11, Solid(0xFF, 0xE0, 0x6A), h * 0.007);
            Rect(canvas, w * 0.80, h * 0.44, w * 0.014, h * 0.09, Solid(0xFF, 0xE0, 0x6A), h * 0.007);

            // Ship: hull, wings, cockpit and engine flame.
            double sx = w * 0.44, sy = h * 0.80, s = h * 0.13;
            Polygon(canvas, Solid(0x33, 0xC5, 0xFF), sx, sy - s, sx + s * 0.55, sy + s * 0.45, sx - s * 0.55, sy + s * 0.45);
            Polygon(canvas, Solid(0x1E, 0x88, 0xC7), sx - s * 0.55, sy + s * 0.45, sx - s * 1.05, sy + s * 0.80, sx - s * 0.10, sy + s * 0.75);
            Polygon(canvas, Solid(0x1E, 0x88, 0xC7), sx + s * 0.55, sy + s * 0.45, sx + s * 1.05, sy + s * 0.80, sx + s * 0.10, sy + s * 0.75);
            Ellipse(canvas, sx, sy - s * 0.15, s * 0.20, s * 0.28, Solid(0xEA, 0xFF, 0xFF, 0xE6));
            Polygon(canvas, Solid(0xFF, 0x9E, 0x2C, 0xD0), sx - s * 0.26, sy + s * 0.70, sx + s * 0.26, sy + s * 0.70, sx, sy + s * 1.25);
        }

        private static void DrawAsteroid(Canvas canvas, double cx, double cy, double r)
        {
            Ellipse(canvas, cx, cy, r, r * 0.94, Solid(0x8D, 0x6E, 0x63), Solid(0x5D, 0x47, 0x3F), 2);
            Ellipse(canvas, cx - r * 0.34, cy - r * 0.28, r * 0.22, r * 0.18, Solid(0x6F, 0x55, 0x4D));
            Ellipse(canvas, cx + r * 0.28, cy + r * 0.22, r * 0.16, r * 0.13, Solid(0x6F, 0x55, 0x4D));
            Ellipse(canvas, cx + r * 0.18, cy - r * 0.40, r * 0.11, r * 0.09, Solid(0x6F, 0x55, 0x4D));
        }

        // --- whack-a-mole --------------------------------------------------------------

        private static void DrawWhackAMole(Canvas canvas, double w, double h)
        {
            // Grass ground.
            Rect(canvas, 0, h * 0.58, w, h * 0.42, Solid(0x2E, 0x7D, 0x32));
            Rect(canvas, 0, h * 0.58, w, h * 0.03, Solid(0x59, 0xB0, 0x4F));

            // Three burrows, one of them occupied.
            DrawHoleAndMole(canvas, w * 0.22, h * 0.76, h * 0.16, false);
            DrawHoleAndMole(canvas, w * 0.48, h * 0.72, h * 0.18, true);
            DrawHoleAndMole(canvas, w * 0.74, h * 0.80, h * 0.16, false);

            // Mallet, mid-swing.
            Rect(canvas, w * 0.80, h * 0.10, w * 0.035, h * 0.42, Solid(0x8D, 0x6E, 0x63), h * 0.015, 22);
            Rect(canvas, w * 0.71, h * 0.05, w * 0.18, h * 0.12, Solid(0xE0, 0x3B, 0x3B), h * 0.04, 22);
        }

        private static void DrawHoleAndMole(Canvas canvas, double cx, double cy, double r, bool moleUp)
        {
            Ellipse(canvas, cx, cy + r * 0.30, r * 0.90, r * 0.34, Solid(0x1E, 0x14, 0x0C));
            if (!moleUp)
            {
                Ellipse(canvas, cx, cy + r * 0.34, r * 0.72, r * 0.24, Solid(0x2B, 0x1C, 0x11));
                return;
            }

            Brush fur = Solid(0x8A, 0x62, 0x45);
            Ellipse(canvas, cx, cy - r * 0.10, r * 0.58, r * 0.66, fur);
            Ellipse(canvas, cx - r * 0.46, cy - r * 0.48, r * 0.16, r * 0.16, fur);
            Ellipse(canvas, cx + r * 0.46, cy - r * 0.48, r * 0.16, r * 0.16, fur);
            Ellipse(canvas, cx, cy + r * 0.10, r * 0.30, r * 0.24, Solid(0xC7, 0xA6, 0x86));
            Ellipse(canvas, cx, cy + r * 0.04, r * 0.12, r * 0.09, Solid(0x2B, 0x1C, 0x11));
            Ellipse(canvas, cx - r * 0.22, cy - r * 0.26, r * 0.07, r * 0.09, Solid(0x1B, 0x12, 0x0A));
            Ellipse(canvas, cx + r * 0.22, cy - r * 0.26, r * 0.07, r * 0.09, Solid(0x1B, 0x12, 0x0A));
        }

        // --- simon says ----------------------------------------------------------------

        private static void DrawSimonSays(Canvas canvas, double w, double h)
        {
            // Four gesture pads, laid out like the game's own tile grid.
            double size = Math.Min(w, h) * 0.28;
            double gap = Math.Min(w, h) * 0.035;
            double left = w * 0.5 - size - gap * 0.5;
            double top = h * 0.5 - size - gap * 0.5;

            DrawPad(canvas, left, top, size, Solid(0x8E, 0x3A, 0x3A), "Lean left");
            DrawPad(canvas, left + size + gap, top, size, Solid(0x3A, 0x7A, 0x3E), "Lean right");
            DrawPad(canvas, left, top + size + gap, size, Solid(0x2A, 0x5F, 0x8E), "Raise hand");
            DrawPad(canvas, left + size + gap, top + size + gap, size, Solid(0xE8, 0x43, 0x4C), "Jump");

            // A music note echoing the round-start chime.
            double nx = w * 0.84, ny = h * 0.80;
            Line(canvas, nx + h * 0.05, ny - h * 0.16, nx + h * 0.05, ny, Solid(0xFF, 0xD4, 0x47), 4);
            Line(canvas, nx + h * 0.05, ny - h * 0.16, nx + h * 0.13, ny - h * 0.13, Solid(0xFF, 0xD4, 0x47), 4);
            Ellipse(canvas, nx + h * 0.01, ny + h * 0.01, h * 0.032, h * 0.024, Solid(0xFF, 0xD4, 0x47));
        }

        /// <summary>A lit/unlit gesture tile. The first tile is drawn "hot" (full colour plus a
        /// white rim) so the cover shows what an active pad looks like.</summary>
        private static void DrawPad(Canvas canvas, double x, double y, double size, Brush fill, string label)
        {
            Rect(canvas, x, y, size, size, fill, size * 0.12);
            Rect(canvas, x + size * 0.09, y + size * 0.09, size * 0.82, size * 0.82, Solid(0xFF, 0xFF, 0xFF, 0x24), size * 0.09);

            var text = new TextBlock
            {
                Text = label,
                FontSize = size * 0.16,
                Foreground = Solid(0xFF, 0xFF, 0xFF, 0xDD),
                TextWrapping = TextWrapping.Wrap,
                Width = size * 0.82,
                TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(text, x + size * 0.09);
            Canvas.SetTop(text, y + size * 0.40);
            Add(canvas, text);
        }

        /// <summary>Deterministic pseudo-random in [0,1) - keeps generated details (such as the
        /// starfield) identical on every redraw instead of flickering between menu poses.</summary>
        private static double Rnd(int seed)
        {
            double value = Math.Sin(seed * 12.9898) * 43758.5453;
            return value - Math.Floor(value);
        }
    }
}
