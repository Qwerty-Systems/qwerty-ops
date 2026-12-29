using System;
using System.Windows;
using System.Windows.Media;

namespace KinectSuite.Games.FruitNinja
{
    public enum FruitKind { Apple, Orange, Watermelon, Lemon, Bomb }

    /// <summary>A single falling fruit (or bomb) in play. Pure data + physics, no WPF visuals
    /// other than the brush color/glyph, so it's easy to unit-test the physics separately from rendering.</summary>
    public class FruitEntity
    {
        public FruitKind Kind;
        public Point Position;
        public Vector Velocity;
        public double Radius;
        public bool Sliced;
        public double SliceAge; // seconds since slice, drives the split/fade animation
        public double RotationDeg;
        public double RotationSpeed;

        private static readonly Random Rng = new Random();

        public static FruitEntity SpawnRandom(double canvasWidth, double canvasHeight, bool allowBomb)
        {
            bool isBomb = allowBomb && Rng.NextDouble() < 0.12;
            var kind = isBomb ? FruitKind.Bomb : (FruitKind)Rng.Next(0, 4);

            double x = canvasWidth * (0.15 + Rng.NextDouble() * 0.7);
            double vx = (Rng.NextDouble() - 0.5) * 120; // px/s sideways drift

            // Launch speed tuned so the fruit apexes roughly in the upper-middle of the canvas.
            double vy = -(canvasHeight * 0.95 + Rng.NextDouble() * 120);

            return new FruitEntity
            {
                Kind = kind,
                Position = new Point(x, canvasHeight + 40),
                Velocity = new Vector(vx, vy),
                Radius = kind == FruitKind.Bomb ? 30 : 34 + Rng.NextDouble() * 10,
                RotationSpeed = (Rng.NextDouble() - 0.5) * 220,
            };
        }

        public void Update(double dtSeconds, double gravity)
        {
            Velocity = new Vector(Velocity.X, Velocity.Y + gravity * dtSeconds);
            Position = new Point(Position.X + Velocity.X * dtSeconds, Position.Y + Velocity.Y * dtSeconds);
            RotationDeg += RotationSpeed * dtSeconds;
            if (Sliced) SliceAge += dtSeconds;
        }

        public bool IsOffScreen(double canvasHeight) => Position.Y - Radius > canvasHeight + 60;

        public Brush GetBrush()
        {
            switch (Kind)
            {
                case FruitKind.Apple: return new SolidColorBrush(Color.FromRgb(0xE8, 0x4C, 0x4C));
                case FruitKind.Orange: return new SolidColorBrush(Color.FromRgb(0xFF, 0x9E, 0x2C));
                case FruitKind.Watermelon: return new SolidColorBrush(Color.FromRgb(0x4C, 0xC9, 0x6B));
                case FruitKind.Lemon: return new SolidColorBrush(Color.FromRgb(0xF5, 0xE0, 0x50));
                case FruitKind.Bomb: return new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22));
                default: return Brushes.White;
            }
        }
    }
}
