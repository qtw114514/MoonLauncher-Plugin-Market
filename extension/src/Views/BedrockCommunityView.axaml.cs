using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace MoonLauncher.BedrockExtension.Views
{
    public partial class BedrockCommunityView : UserControl
    {
        public BedrockCommunityView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
