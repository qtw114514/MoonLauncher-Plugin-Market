using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.RustMcExtension.Views
{
    public partial class RustMcDownloadView : UserControl
    {
        public RustMcDownloadView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
