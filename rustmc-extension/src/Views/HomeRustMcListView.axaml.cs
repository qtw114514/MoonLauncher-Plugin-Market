using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.RustMcExtension.Views
{
    public partial class HomeRustMcListView : UserControl
    {
        public HomeRustMcListView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
