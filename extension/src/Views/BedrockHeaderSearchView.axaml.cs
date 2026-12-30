using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.BedrockExtension.Views
{
    public partial class BedrockHeaderSearchView : UserControl
    {
        public BedrockHeaderSearchView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
