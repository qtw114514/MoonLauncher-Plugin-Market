using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.BedrockExtension.Views
{
    public partial class BedrockDownloadView : UserControl
    {
        public BedrockDownloadView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
