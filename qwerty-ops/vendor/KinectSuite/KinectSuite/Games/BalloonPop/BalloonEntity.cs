using System;
using System.Windows;
using System.Windows.Media;

namespace KinectSuite.Games.BalloonPop
{
    public class BalloonEntity
    {
        public Point Position;
        public double Radius = 36;
        public double RiseSpeed;
        public Brush Color;
        public bool Popped;
        public double PopAge;

        private static readonly Random Rng = new Random();
        private static readonly Brush[] Palette =
        {
            Brushes.HotPink, Brushes.DeepSkyBlue, Brushes.MediumSeaGreen, Brushes.Orange, Brushes.MediumPurple
        };

        public static BalloonEntity SpawnRandom(double canvasWidth, double canvasHeight)
        {
            return new BalloonEntity
            {
                Position = new Point(canvasWidth * (0.08 + Rng.NextDouble() * 0.84), canvasHeight + 40),
                RiseSpeed = 55 + Rng.NextDouble() * 55,
                Color = Palette[Rng.Next(Palette.Length)],
            };
        }

        public void Update(double dt)
        {
            Position = new Point(Position.X, Position.Y - RiseSpeed * dt);
            if (Popped) PopAge += dt;
        }

        public bool IsOffScreen() => Position.Y + Radius < -40;
    }
}
