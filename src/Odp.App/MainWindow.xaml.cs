using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Odp.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "Open Display Panel";
        SystemBackdrop = new MicaBackdrop();
    }
}
