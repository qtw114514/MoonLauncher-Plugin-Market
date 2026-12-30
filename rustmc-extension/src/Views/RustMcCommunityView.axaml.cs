using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.RustMcExtension.Views
{
    public partial class RustMcCommunityView : UserControl
    {
        public RustMcCommunityView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
