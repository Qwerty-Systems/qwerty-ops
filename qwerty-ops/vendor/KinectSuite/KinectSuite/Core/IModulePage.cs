namespace KinectSuite.Core
{
    /// <summary>
    /// Implemented by every page/game hosted inside <see cref="MainWindow"/>'s content
    /// area. Lets the shell start/stop per-page work (game loops, gesture subscriptions)
    /// only while that page is actually visible, instead of every module running its
    /// Kinect event handlers all the time in the background.
    /// </summary>
    public interface IModulePage
    {
        void OnActivated();
        void OnDeactivated();
    }
}
