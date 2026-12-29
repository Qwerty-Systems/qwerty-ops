using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using KinectSuite.Core;
using KinectSuite.Core.Networking;
using Microsoft.Kinect;

namespace KinectSuite.Modules
{
    /// <summary>
    /// Two independent robotics-oriented tools in one page:
    ///  1. Body-lean teleop - continuously publishes geometry_msgs/Twist-equivalent
    ///     linear/angular values derived from torso lean, mirrored to ROS/MQTT/serial.
    ///  2. Arm angle mimicry - live shoulder/elbow angles for both arms with a simple
    ///     2-link schematic, for testing joint-angle math before wiring it to real servos.
    /// </summary>
    public partial class RoboticsHubPage : UserControl, IModulePage
    {
        private const double DeadzoneMeters = 0.035;
        private bool _teleopEnabled;
        private DateTime _lastZeroSent = DateTime.MinValue;

        public RoboticsHubPage()
        {
            InitializeComponent();
        }

        public void OnActivated()
        {
            KinectManager.Instance.EnsureStarted();
            EventBus.Instance.SkeletonSnapshotReady += OnSnapshot;
        }

        public void OnDeactivated()
        {
            EventBus.Instance.SkeletonSnapshotReady -= OnSnapshot;
        }

        private void TeleopEnabled_Changed(object sender, RoutedEventArgs e)
        {
            _teleopEnabled = TeleopEnabledCheck.IsChecked == true;
            if (_teleopEnabled) EventBus.Instance.Start();
            if (!_teleopEnabled) SendDrive(0, 0);
        }

        private void EmergencyStop_Click(object sender, RoutedEventArgs e)
        {
            TeleopEnabledCheck.IsChecked = false;
            SendDrive(0, 0);
        }

        private void OnSnapshot(object sender, SkeletonSnapshot snap)
        {
            Dispatcher.Invoke(() =>
            {
                UpdateArmAngles(snap);
                if (_teleopEnabled) UpdateTeleop(snap);
            });
        }

        private void UpdateTeleop(SkeletonSnapshot snap)
        {
            if (!snap.Joints.TryGetValue(JointType.ShoulderCenter, out var shoulder) ||
                !snap.Joints.TryGetValue(JointType.HipCenter, out var hip))
                return;

            double forwardLean = hip.Z - shoulder.Z; // positive = leaning toward the sensor
            double sideLean = shoulder.X - hip.X;    // positive = leaning to their right

            double maxLinear = MaxLinearSlider.Value;
            double maxAngular = MaxAngularSlider.Value;

            double linear = Math.Abs(forwardLean) < DeadzoneMeters ? 0 : Clamp(forwardLean * 3.0, -maxLinear, maxLinear);
            double angular = Math.Abs(sideLean) < DeadzoneMeters ? 0 : Clamp(-sideLean * 4.0, -maxAngular, maxAngular);

            SendDrive(linear, angular);
        }

        private async void SendDrive(double linear, double angular)
        {
            CommandText.Text = $"linear: {linear:F2}  angular: {angular:F2}";

            // Avoid spamming zero commands once we've already stopped - but always send at
            // least one so downstream systems reliably see the stop.
            bool isZero = Math.Abs(linear) < 0.001 && Math.Abs(angular) < 0.001;
            if (isZero && (DateTime.Now - _lastZeroSent) < TimeSpan.FromSeconds(1)) return;
            if (isZero) _lastZeroSent = DateTime.Now;

            if (OutputRosCheck.IsChecked == true && IntegrationsHub.Ros.IsConnected)
            {
                string topic = AppConfig.Get(AppConfig.Keys.RosCmdVelTopic, "/cmd_vel");
                await IntegrationsHub.Ros.PublishTwistAsync(topic, linear, angular);
            }

            if (OutputMqttCheck.IsChecked == true && IntegrationsHub.Mqtt.IsConnected)
            {
                string json = $"{{\"linear\":{linear.ToString("F3", CultureInfo.InvariantCulture)},\"angular\":{angular.ToString("F3", CultureInfo.InvariantCulture)}}}";
                await IntegrationsHub.Mqtt.PublishRawAsync(AppConfig.Get(AppConfig.Keys.MqttTopicPrefix, "kinect") + "/teleop", json);
            }

            if (OutputSerialCheck.IsChecked == true && IntegrationsHub.Serial.IsOpen)
            {
                IntegrationsHub.Serial.SendLine($"RAW:DRIVE:{linear:F2}:{angular:F2}");
            }
        }

        private void UpdateArmAngles(SkeletonSnapshot snap)
        {
            double? leftShoulderAngle = TryAngle(snap, JointType.HipCenter, JointType.ShoulderLeft, JointType.ElbowLeft);
            double? leftElbowAngle = TryAngle(snap, JointType.ShoulderLeft, JointType.ElbowLeft, JointType.WristLeft);
            double? rightShoulderAngle = TryAngle(snap, JointType.HipCenter, JointType.ShoulderRight, JointType.ElbowRight);
            double? rightElbowAngle = TryAngle(snap, JointType.ShoulderRight, JointType.ElbowRight, JointType.WristRight);

            LeftArmText.Text = $"shoulder: {Fmt(leftShoulderAngle)}  elbow: {Fmt(leftElbowAngle)}";
            RightArmText.Text = $"shoulder: {Fmt(rightShoulderAngle)}  elbow: {Fmt(rightElbowAngle)}";

            DrawArm(80, leftShoulderAngle ?? 160, leftElbowAngle ?? 170, true);
            DrawArm(280, rightShoulderAngle ?? 160, rightElbowAngle ?? 170, false);
        }

        private static double? TryAngle(SkeletonSnapshot snap, JointType a, JointType b, JointType c)
        {
            if (!snap.Joints.TryGetValue(a, out var pa)) return null;
            if (!snap.Joints.TryGetValue(b, out var pb)) return null;
            if (!snap.Joints.TryGetValue(c, out var pc)) return null;
            return SkeletonMath.AngleAtVertex(pa, pb, pc);
        }

        private static string Fmt(double? v) => v.HasValue ? $"{v.Value:F0}°" : "--";

        private void DrawArm(double pivotX, double shoulderAngleDeg, double elbowAngleDeg, bool isLeft)
        {
            // Remove any previous drawing for this arm (tagged by pivotX).
            for (int i = ArmCanvas.Children.Count - 1; i >= 0; i--)
            {
                if (ArmCanvas.Children[i] is FrameworkElement fe && fe.Tag is double tagX && Math.Abs(tagX - pivotX) < 0.01)
                    ArmCanvas.Children.RemoveAt(i);
            }

            double pivotY = 40;
            double upperLen = 110, foreLen = 100;

            // Map the "hip-shoulder-elbow" angle (0 = arm folded onto torso, 180 = arm
            // straight out opposite the torso) onto a screen angle where 90 = straight down.
            double dir = isLeft ? 1 : -1;
            double upperRad = (180 - shoulderAngleDeg) * Math.PI / 180.0 * dir + Math.PI / 2;
            var elbowPt = new Point(pivotX + Math.Cos(upperRad) * upperLen, pivotY + Math.Sin(upperRad) * upperLen);

            double elbowBendRad = (180 - elbowAngleDeg) * Math.PI / 180.0 * dir;
            double foreRad = upperRad + elbowBendRad;
            var wristPt = new Point(elbowPt.X + Math.Cos(foreRad) * foreLen, elbowPt.Y + Math.Sin(foreRad) * foreLen);

            var upperLine = new Line { X1 = pivotX, Y1 = pivotY, X2 = elbowPt.X, Y2 = elbowPt.Y, Stroke = (Brush)FindResource("AccentBrush"), StrokeThickness = 8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Tag = pivotX };
            var foreLine = new Line { X1 = elbowPt.X, Y1 = elbowPt.Y, X2 = wristPt.X, Y2 = wristPt.Y, Stroke = (Brush)FindResource("AccentBrush2"), StrokeThickness = 6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Tag = pivotX };
            var pivotDot = new Ellipse { Width = 14, Height = 14, Fill = Brushes.White, Tag = pivotX };
            Canvas.SetLeft(pivotDot, pivotX - 7); Canvas.SetTop(pivotDot, pivotY - 7);
            var wristDot = new Ellipse { Width = 10, Height = 10, Fill = Brushes.OrangeRed, Tag = pivotX };
            Canvas.SetLeft(wristDot, wristPt.X - 5); Canvas.SetTop(wristDot, wristPt.Y - 5);

            ArmCanvas.Children.Add(upperLine);
            ArmCanvas.Children.Add(foreLine);
            ArmCanvas.Children.Add(pivotDot);
            ArmCanvas.Children.Add(wristDot);
        }

        private static double Clamp(double v, double min, double max) => Math.Max(min, Math.Min(max, v));
    }
}
