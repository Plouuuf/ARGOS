using Avalonia.Controls;

namespace Argos.Views.Apps.Intradef;

public partial class IntradefAppView : UserControl
{
    public IntradefAppView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => (DataContext as IDisposable)?.Dispose();
    }
}
