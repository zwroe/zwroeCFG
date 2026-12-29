using System.Windows;
using System.Windows.Controls;

namespace Rebind.Views
{
    public partial class WindowControls : UserControl
    {
        public WindowControls() => InitializeComponent();

        private void Minimize(object sender, RoutedEventArgs e) =>
            SystemCommands.MinimizeWindow(Window.GetWindow(this));

        private void Maximize(object sender, RoutedEventArgs e)
        {
            var window = Window.GetWindow(this);
            if (window.WindowState == WindowState.Maximized)
                SystemCommands.RestoreWindow(window);
            else
                SystemCommands.MaximizeWindow(window);
        }

        private void CloseWindow(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
    }
}
