using System;
using System.IO.Ports;

namespace KinectSuite.Core.Hardware
{
    /// <summary>
    /// Talks to an Arduino (or any microcontroller) over a plain serial connection using
    /// a tiny newline-delimited text protocol - easy to implement on the microcontroller
    /// side in a few lines of code, and easy to read on a serial monitor while debugging.
    /// Pairs with the example sketch in <c>/arduino/KinectSuiteBridge/KinectSuiteBridge.ino</c>.
    ///
    /// Protocol (one command per line, newline-terminated):
    ///   SERVO:&lt;channel&gt;:&lt;angle&gt;     e.g. SERVO:0:90     - set servo on channel 0 to 90 degrees
    ///   LED:&lt;channel&gt;:&lt;0|1&gt;          e.g. LED:1:1        - turn LED/relay on channel 1 on
    ///   PWM:&lt;channel&gt;:&lt;0-255&gt;        e.g. PWM:2:128      - set a PWM output to ~50%
    ///   RAW:&lt;text&gt;                    escape hatch for anything else you want to add
    /// </summary>
    public class SerialDeviceController : IDisposable
    {
        private SerialPort _port;

        public bool IsOpen => _port != null && _port.IsOpen;
        public event EventHandler<string> LineReceived;
        public event EventHandler<string> Error;

        public static string[] GetAvailablePorts() => SerialPort.GetPortNames();

        public bool Open(string portName, int baudRate)
        {
            try
            {
                Close();
                _port = new SerialPort(portName, baudRate <= 0 ? 9600 : baudRate)
                {
                    NewLine = "\n",
                    ReadTimeout = 500,
                    WriteTimeout = 500,
                };
                _port.DataReceived += OnDataReceived;
                _port.Open();
                return true;
            }
            catch (Exception ex)
            {
                Error?.Invoke(this, ex.Message);
                return false;
            }
        }

        public void Close()
        {
            if (_port == null) return;
            try
            {
                _port.DataReceived -= OnDataReceived;
                if (_port.IsOpen) _port.Close();
            }
            catch { /* ignore */ }
            finally
            {
                _port.Dispose();
                _port = null;
            }
        }

        private void OnDataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                string line = _port.ReadLine();
                LineReceived?.Invoke(this, line);
            }
            catch { /* timeout / partial read - ignore, next event will catch up */ }
        }

        public void SendServo(int channel, double angleDegrees)
        {
            int clamped = (int)Math.Max(0, Math.Min(180, angleDegrees));
            SendLine($"SERVO:{channel}:{clamped}");
        }

        public void SendLed(int channel, bool on) => SendLine($"LED:{channel}:{(on ? 1 : 0)}");

        public void SendPwm(int channel, int value0to255) => SendLine($"PWM:{channel}:{Math.Max(0, Math.Min(255, value0to255))}");

        public void SendLine(string command)
        {
            if (!IsOpen) return;
            try { _port.WriteLine(command); }
            catch (Exception ex) { Error?.Invoke(this, ex.Message); }
        }

        public void Dispose() => Close();
    }
}
