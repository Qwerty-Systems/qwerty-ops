using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using KinectSuite.Core;
using Microsoft.Kinect;

namespace KinectSuite.Modules
{
    /// <summary>
    /// Live color or depth video with a skeleton skeleton overlay drawn on top - the
    /// classic "is the sensor actually seeing me correctly" sanity check tool, similar
    /// in spirit to the viewers bundled with dp.kinect / TT_FAAST.
    /// </summary>
    public partial class SkeletonViewerPage : UserControl, IModulePage
    {
        private WriteableBitmap _colorBitmap;
        private WriteableBitmap _depthBitmap;
        private bool _showDepth;
        private Skeleton[] _lastSkeletons;

        private static readonly JointType[][] Bones =
        {
            new[] { JointType.Head, JointType.ShoulderCenter },
            new[] { JointType.ShoulderCenter, JointType.ShoulderLeft },
            new[] { JointType.ShoulderCenter, JointType.ShoulderRight },
            new[] { JointType.ShoulderCenter, JointType.Spine },
            new[] { JointType.Spine, JointType.HipCenter },
            new[] { JointType.HipCenter, JointType.HipLeft },
            new[] { JointType.HipCenter, JointType.HipRight },
            new[] { JointType.ShoulderLeft, JointType.ElbowLeft },
            new[] { JointType.ElbowLeft, JointType.WristLeft },
            new[] { JointType.WristLeft, JointType.HandLeft },
            new[] { JointType.ShoulderRight, JointType.ElbowRight },
            new[] { JointType.ElbowRight, JointType.WristRight },
            new[] { JointType.WristRight, JointType.HandRight },
            new[] { JointType.HipLeft, JointType.KneeLeft },
            new[] { JointType.KneeLeft, JointType.AnkleLeft },
            new[] { JointType.AnkleLeft, JointType.FootLeft },
            new[] { JointType.HipRight, JointType.KneeRight },
            new[] { JointType.KneeRight, JointType.AnkleRight },
            new[] { JointType.AnkleRight, JointType.FootRight },
        };

        public SkeletonViewerPage()
        {
            InitializeComponent();
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            KinectManager.Instance.ColorFrameReady += OnColorFrameReady;
            KinectManager.Instance.DepthFrameReady += OnDepthFrameReady;
            KinectManager.Instance.SkeletonsReady += OnSkeletonsReady;
        }

        public void OnDeactivated()
        {
            KinectManager.Instance.ColorFrameReady -= OnColorFrameReady;
            KinectManager.Instance.DepthFrameReady -= OnDepthFrameReady;
            KinectManager.Instance.SkeletonsReady -= OnSkeletonsReady;
        }

        private void ModeToggle_Click(object sender, RoutedEventArgs e)
        {
            _showDepth = !_showDepth;
            ModeToggle.Content = _showDepth ? "Show Color Feed" : "Show Depth Feed";
        }

        private void Recalibrate_Click(object sender, RoutedEventArgs e)
        {
            var primary = KinectManager.PrimarySkeleton(_lastSkeletons);
            // Recalibration is handled by whichever gesture engine a game owns; here we
            // just confirm to the user that a tracked skeleton is available to calibrate from.
            InfoText.Text = primary != null ? "Ready to calibrate (stand naturally)." : "No tracked skeleton to calibrate from.";
        }

        private void OnColorFrameReady(object sender, ColorFrameReadyArgs e)
        {
            if (_showDepth) return;

            if (_colorBitmap == null || _colorBitmap.PixelWidth != e.Width || _colorBitmap.PixelHeight != e.Height)
                _colorBitmap = new WriteableBitmap(e.Width, e.Height, 96, 96, PixelFormats.Bgr32, null);

            _colorBitmap.WritePixels(new Int32Rect(0, 0, e.Width, e.Height), e.Pixels, e.Width * 4, 0);
            VideoImage.Source = _colorBitmap;
        }

        private void OnDepthFrameReady(object sender, DepthFrameReadyArgs e)
        {
            if (!_showDepth) return;

            if (_depthBitmap == null || _depthBitmap.PixelWidth != e.Width || _depthBitmap.PixelHeight != e.Height)
                _depthBitmap = new WriteableBitmap(e.Width, e.Height, 96, 96, PixelFormats.Gray8, null);

            var gray = new byte[e.Width * e.Height];
            for (int i = 0; i < e.RawDepth.Length; i++)
            {
                int depthMm = e.RawDepth[i] >> 3; // low 3 bits are player index
                // Map ~800mm..4000mm usable range to 255..0 (closer = brighter).
                int shade = depthMm == 0 ? 0 : (int)Math.Max(0, 255 - (depthMm - 800) / 12.5);
                gray[i] = (byte)Math.Min(255, Math.Max(0, shade));
            }

            _depthBitmap.WritePixels(new Int32Rect(0, 0, e.Width, e.Height), gray, e.Width, 0);
            VideoImage.Source = _depthBitmap;
        }

        private void OnSkeletonsReady(object sender, SkeletonsReadyArgs e)
        {
            _lastSkeletons = e.Skeletons;
            DrawSkeletons(e.Skeletons);
        }

        private void DrawSkeletons(Skeleton[] skeletons)
        {
            OverlayCanvas.Children.Clear();
            if (skeletons == null || KinectManager.Instance.Sensor == null) return;

            double w = OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : 640;
            double h = OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : 480;

            int tracked = 0;
            foreach (var skeleton in skeletons)
            {
                if (skeleton.TrackingState != SkeletonTrackingState.Tracked) continue;
                tracked++;

                foreach (var bone in Bones)
                    DrawBone(skeleton, bone[0], bone[1], w, h);

                foreach (Joint joint in skeleton.Joints)
                {
                    if (joint.TrackingState == JointTrackingState.NotTracked) continue;
                    var p = ToScreen(joint.Position, w, h);
                    var dot = new Ellipse
                    {
                        Width = 8,
                        Height = 8,
                        Fill = joint.TrackingState == JointTrackingState.Inferred
                            ? Brushes.Orange
                            : (Brush)FindResource("AccentBrush2")
                    };
                    Canvas.SetLeft(dot, p.X - 4);
                    Canvas.SetTop(dot, p.Y - 4);
                    OverlayCanvas.Children.Add(dot);
                }
            }

            InfoText.Text = $"{tracked} skeleton(s) tracked";
        }

        private void DrawBone(Skeleton skeleton, JointType a, JointType b, double w, double h)
        {
            var ja = skeleton.Joints[a];
            var jb = skeleton.Joints[b];
            if (ja.TrackingState == JointTrackingState.NotTracked || jb.TrackingState == JointTrackingState.NotTracked) return;

            var pa = ToScreen(ja.Position, w, h);
            var pb = ToScreen(jb.Position, w, h);

            var line = new Line
            {
                X1 = pa.X, Y1 = pa.Y, X2 = pb.X, Y2 = pb.Y,
                Stroke = (Brush)FindResource("AccentBrush"),
                StrokeThickness = 3
            };
            OverlayCanvas.Children.Add(line);
        }

        private Point ToScreen(SkeletonPoint p, double w, double h)
        {
            var sensor = KinectManager.Instance.Sensor;
            if (sensor == null) return new Point(0, 0);
            var colorPoint = sensor.CoordinateMapper.MapSkeletonPointToColorPoint(p, ColorImageFormat.RgbResolution640x480Fps30);
            return new Point(SkeletonMath.MapColorXToScreen(colorPoint.X, 640.0, w), colorPoint.Y / 480.0 * h);
        }
    }
}
