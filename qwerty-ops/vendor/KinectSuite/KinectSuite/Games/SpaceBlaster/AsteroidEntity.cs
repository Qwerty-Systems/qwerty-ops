using System;
using System.Windows;

namespace KinectSuite.Games.SpaceBlaster
{
    public class AsteroidEntity
    {
        public Point Position;
        public double Radius;
        public double Speed;
        public int Hp;
        public double RotationDeg;
        public double RotationSpeed;

        private static readonly Random Rng = new Random();

        public static AsteroidEntity SpawnRandom(double canvasWidth, double difficultyScale)
        {
            double radius = 22 + Rng.NextDouble() * 26;
            return new AsteroidEntity
            {
                Position = new Point(canvasWidth * (0.08 + Rng.NextDouble() * 0.84), -radius - 10),
                Radius = radius,
                Speed = (40 + Rng.NextDouble() * 40) * difficultyScale,
                Hp = radius > 38 ? 3 : radius > 28 ? 2 : 1,
                RotationSpeed = (Rng.NextDouble() - 0.5) * 90,
            };
        }

        public void Update(double dt)
        {
            Position = new Point(Position.X, Position.Y + Speed * dt);
            RotationDeg += RotationSpeed * dt;
        }
    }

    public class ProjectileEntity
    {
        public Point Position;
        public Vector Velocity;
        public void Update(double dt) => Position = new Point(Position.X + Velocity.X * dt, Position.Y + Velocity.Y * dt);
    }
}
