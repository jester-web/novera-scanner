using System.Windows;

namespace NoveraScanner
{
    public partial class App : Application
    {
        public App()
        {
            // Never show a crash dialog to the player; the window shows its own error state.
            DispatcherUnhandledException += (s, e) => e.Handled = true;
        }
    }
}
