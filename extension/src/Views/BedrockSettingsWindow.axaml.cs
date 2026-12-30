using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.BedrockExtension.Views
{
    public partial class BedrockSettingsWindow : Window
    {
        public BedrockSettingsWindow()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
