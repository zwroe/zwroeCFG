using System.Windows;

namespace Rebind
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        }

        protected override void OnDeactivated(EventArgs e)
        {
            Mapper?.CancelBind();
            base.OnDeactivated(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            Mapper.FlushPendingEdits();
            base.OnClosed(e);
        }
    }
}
