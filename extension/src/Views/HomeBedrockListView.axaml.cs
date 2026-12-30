using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.BedrockExtension.Views
{
    public partial class HomeBedrockListView : UserControl
    {
        public HomeBedrockListView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
