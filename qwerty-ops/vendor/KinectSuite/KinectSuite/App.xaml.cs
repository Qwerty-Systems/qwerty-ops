using System;
using System.Windows;
using System.Windows.Threading;

namespace KinectSuite
{
    /// <summary>
    /// Application entry point. Wraps unhandled exceptions so a single misbehaving
    /// module (e.g. a game with a bug) shows a friendly dialog instead of crashing
    /// the whole suite, which is handy while you're experimenting with new features.
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // The agent team must be up BEFORE base.OnStartup, which creates the main window (StartupUri) - the
            // window can resume the hands-free assistant in its constructor. Register the Windows tools, connect
            // the agent to the Kinect and start the heartbeat. Nothing here talks to a model or speaks until the
            // AI assistant is enabled.
            Core.Ai.ToolHub.Bootstrap = Core.Ai.AiToolRegistry.RegisterAll;
            var agentHost = new Core.Ai.KinectAgentHost();
            agentHost.Attach();
            Core.Ai.AgentService.Instance.Start(agentHost);

            base.OnStartup(e);
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { Core.Ai.AgentService.Instance.Stop(); } catch { /* shutting down */ }
            try { Core.Networking.IntegrationsHub.Mcp.Stop(); } catch { /* shutting down */ }
            base.OnExit(e);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show(
                "An unexpected error occurred:\n\n" + FormatException(e.Exception) +
                "\n\nThe application will try to continue running.",
                "Kinect Suite - Error",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            e.Handled = true;
        }

        private static string FormatException(Exception ex)
        {
            if (ex == null) return "Unknown error";
            var inner = ex.InnerException;
            if (inner == null) return ex.Message;
            return ex.Message + "\n\nDetails: " + inner.Message;
        }

        private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception;
            MessageBox.Show(
                "A fatal error occurred:\n\n" + (ex?.Message ?? "Unknown error"),
                "Kinect Suite - Fatal Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
