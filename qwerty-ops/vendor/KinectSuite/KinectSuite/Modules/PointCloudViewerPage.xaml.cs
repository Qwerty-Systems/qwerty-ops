using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using KinectSuite.Core;
using Microsoft.Kinect;

namespace KinectSuite.Modules
{
    /// <summary>
    /// A lightweight, dependency-free 3D point cloud viewer for the depth stream. Rather
    /// than using WPF's Viewport3D (which struggles with tens of thousands of per-frame
    /// updated points), this projects real-world XYZ points - obtained from
    /// <c>CoordinateMapper.MapDepthPointToSkeletonPoint</c>, i.e. genuine depth-camera
    /// geometry, not a simulation - through a hand-rolled rotation + perspective
    /// projection onto a 2D canvas, using a reused pool of small rectangles so we're only
    /// ever updating positions/colors, never recreating thousands of UI elements a frame.
    /// This is a great way to sanity-check the depth camera's field of view, range, and
    /// noise characteristics.
    /// </summary>
    public partial class PointCloudViewerPage : UserControl, IModulePage
    {
        private int _step = 6; // sample every Nth depth pixel in both axes
        private short[] _latestDepth;
        private int _depthWidth, _depthHeight;
        private readonly List<Rectangle> _pointPool = new List<Rectangle>();
        private static readonly Brush[] DepthBrushes = BuildDepthBrushLut();

        private double _yaw = 0.4, _pitch = 0.15, _zoom = 220;
        private Point _lastMouse;
        private bool _dragging;

        public PointCloudViewerPage()
        {
            InitializeComponent();
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.DepthFrameReady += OnDepthFrameReady;
            CompositionTarget.Rendering += OnRendering;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.DepthFrameReady -= OnDepthFrameReady;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void Density_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // Ignore ValueChanged notifications raised while the XAML is still loading.
            // WPF coerces the default Slider.Value into [Minimum, Maximum], firing this
            // handler before EndInit() runs and before PointCanvas is created; the
            // RebuildPool() call would then dereference a null PointCanvas. Real changes
            // come from the user, at which point IsInitialized is true and the field is set.
            if (!IsInitialized) return;

            _step = Math.Max(2, (int)e.NewValue);
            RebuildPool();
        }

        private void OnDepthFrameReady(object sender, DepthFrameReadyArgs e)
        {
            _latestDepth = e.RawDepth;
            _depthWidth = e.Width;
            _depthHeight = e.Height;
        }

        private void RebuildPool()
        {
            PointCanvas.Children.Clear();
            _pointPool.Clear();
            if (_depthWidth == 0) return;

            int count = (_depthWidth / _step) * (_depthHeight / _step);
            for (int i = 0; i < count; i++)
            {
                var r = new Rectangle { Width = 2, Height = 2, Fill = Brushes.CornflowerBlue };
                _pointPool.Add(r);
                PointCanvas.Children.Add(r);
            }
        }

        private void OnRendering(object sender, EventArgs e)
        {
            var sensor = KinectManager.Instance.Sensor;
            if (sensor == null || _latestDepth == null) return;

            if (_pointPool.Count == 0) RebuildPool();
            if (_pointPool.Count == 0) return;

            double w = PointCanvas.ActualWidth > 0 ? PointCanvas.ActualWidth : 900;
            double h = PointCanvas.ActualHeight > 0 ? PointCanvas.ActualHeight : 560;
            double cosY = Math.Cos(_yaw), sinY = Math.Sin(_yaw);
            double cosP = Math.Cos(_pitch), sinP = Math.Sin(_pitch);

            int poolIndex = 0;
            for (int y = 0; y < _depthHeight && poolIndex < _pointPool.Count; y += _step)
            {
                for (int x = 0; x < _depthWidth && poolIndex < _pointPool.Count; x += _step)
                {
                    var rect = _pointPool[poolIndex++];
                    int idx = y * _depthWidth + x;
                    if (idx >= _latestDepth.Length) { rect.Visibility = Visibility.Collapsed; continue; }

                    int depthMm = _latestDepth[idx] >> 3;
                    if (depthMm <= 0) { rect.Visibility = Visibility.Collapsed; continue; }

                    var depthPoint = new DepthImagePoint { X = x, Y = y, Depth = depthMm };
                    var skeletonPoint = sensor.CoordinateMapper.MapDepthPointToSkeletonPoint(DepthImageFormat.Resolution640x480Fps30, depthPoint);

                    // Center the cloud roughly in front of the sensor, then rotate.
                    double px = skeletonPoint.X;
                    double py = -skeletonPoint.Y;
                    double pz = skeletonPoint.Z - 2.0; // recenter around ~2m so rotation pivots near the subject

                    // Yaw (around vertical axis) then pitch (around horizontal axis).
                    double x1 = px * cosY + pz * sinY;
                    double z1 = -px * sinY + pz * cosY;
                    double y1 = py * cosP - z1 * sinP;
                    double z2 = py * sinP + z1 * cosP;

                    double distance = z2 + 4.0; // keep the camera behind the cloud
                    if (distance <= 0.05) { rect.Visibility = Visibility.Collapsed; continue; }

                    double scale = _zoom / distance;
                    double screenX = w / 2 + x1 * scale;
                    double screenY = h / 2 + y1 * scale;

                    if (screenX < -10 || screenX > w + 10 || screenY < -10 || screenY > h + 10)
                    {
                        rect.Visibility = Visibility.Collapsed;
                        continue;
                    }

                    rect.Visibility = Visibility.Visible;
                    double size = Math.Max(1.5, Math.Min(6, scale * 0.03));
                    rect.Width = size;
                    rect.Height = size;
                    rect.Fill = DepthToBrush(depthMm);
                    Canvas.SetLeft(rect, screenX - size / 2);
                    Canvas.SetTop(rect, screenY - size / 2);
                }
            }

            // Hide any leftover pooled points beyond what this frame produced.
            for (; poolIndex < _pointPool.Count; poolIndex++)
                _pointPool[poolIndex].Visibility = Visibility.Collapsed;
        }

        private static Brush[] BuildDepthBrushLut()
        {
            var lut = new Brush[64];
            for (int i = 0; i < lut.Length; i++)
            {
                double t = i / (lut.Length - 1.0);
                byte r = (byte)(255 * (1 - t));
                byte g = (byte)(120 + 80 * (1 - Math.Abs(t - 0.5) * 2));
                byte b = (byte)(255 * t);
                lut[i] = new SolidColorBrush(Color.FromRgb(r, g, b));
                if (lut[i].CanFreeze) lut[i].Freeze();
            }
            return lut;
        }

        private static Brush DepthToBrush(int depthMm)
        {
            double t = Math.Max(0, Math.Min(1, (depthMm - 500) / 4000.0));
            int idx = (int)Math.Round(t * (DepthBrushes.Length - 1));
            return DepthBrushes[idx];
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _lastMouse = e.GetPosition(this);
            (sender as UIElement)?.CaptureMouse();
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _dragging = false;
            (sender as UIElement)?.ReleaseMouseCapture();
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var pos = e.GetPosition(this);
            double dx = pos.X - _lastMouse.X;
            double dy = pos.Y - _lastMouse.Y;
            _lastMouse = pos;

            _yaw += dx * 0.01;
            _pitch = Math.Max(-1.4, Math.Min(1.4, _pitch + dy * 0.01));
        }

        private void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            _zoom = Math.Max(60, Math.Min(900, _zoom + e.Delta * 0.2));
        }
    }
}
