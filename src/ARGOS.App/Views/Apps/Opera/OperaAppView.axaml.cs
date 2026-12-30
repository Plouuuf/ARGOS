using Argos.ViewModels.Opera;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Argos.Views.Apps.Opera;

public partial class OperaAppView : UserControl
{
    public OperaAppView()
    {
        InitializeComponent();
        ZoomIn.Click += (_, _) => Map.ZoomBy(1.4);
        ZoomOut.Click += (_, _) => Map.ZoomBy(1 / 1.4);
        FitMap.Click += (_, _) => Map.Fit();
        SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
    }

    /// <summary>Téléphone ou fenêtre étroite : une colonne (liste puis ordre), panneaux sous la carte et la diffusion.</summary>
    private void ApplyLayout(double width)
    {
        var compact = width < 760;
        if (DataContext is OperaAppViewModel vm) vm.IsCompact = compact;
        MainGrid.ColumnDefinitions = ColumnDefinitions.Parse(compact ? "*,0" : "290,*");
        Grid.SetColumn(DetailPane, compact ? 0 : 1);
        ListPane.BorderThickness = new Thickness(0, 0, compact ? 0 : 1, 0);
        CarteGrid.ColumnDefinitions = ColumnDefinitions.Parse(compact ? "*,0" : "*,300");
        CarteGrid.RowDefinitions = RowDefinitions.Parse(compact ? "*,210" : "*,0");
        Grid.SetColumn(CartePanel, compact ? 0 : 1);
        Grid.SetRow(CartePanel, compact ? 1 : 0);
        CartePanel.BorderThickness = compact ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        DiffusionGrid.ColumnDefinitions = ColumnDefinitions.Parse(compact ? "*,0,0" : "*,18,340");
        Grid.SetColumn(DiffusionSide, compact ? 0 : 2);
        Grid.SetRow(DiffusionSide, compact ? 1 : 0);
        DiffusionSide.Margin = compact ? new Thickness(0, 16, 0, 0) : default;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is OperaAppViewModel vm)
        {
            if (TopLevel.GetTopLevel(this) is { } top) vm.Storage = top.StorageProvider;
            vm.RenderMap = (_, _) => OperaMapControl.RenderAsync(vm);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (DataContext is OperaAppViewModel vm) vm.RenderMap = null;
    }
}
