using System.Windows.Input;
using Argos.Shared.Contracts;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Argos.Views.Apps.Intradef;

/// <summary>Affiche le contenu d'une page Intradef : titres, paragraphes, listes, gras et liens cliquables.</summary>
public sealed class IntradefContent : StackPanel
{
    public static readonly StyledProperty<IReadOnlyList<IntradefMarkup.Block>?> BlocksProperty =
        AvaloniaProperty.Register<IntradefContent, IReadOnlyList<IntradefMarkup.Block>?>(nameof(Blocks));

    public static readonly StyledProperty<ICommand?> LinkCommandProperty =
        AvaloniaProperty.Register<IntradefContent, ICommand?>(nameof(LinkCommand));

    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#1B1B1B"));
    private static readonly IBrush Navy = new SolidColorBrush(Color.Parse("#0B2A66"));
    private static readonly IBrush LinkBrush = new SolidColorBrush(Color.Parse("#0063B1"));

    public IReadOnlyList<IntradefMarkup.Block>? Blocks { get => GetValue(BlocksProperty); set => SetValue(BlocksProperty, value); }
    public ICommand? LinkCommand { get => GetValue(LinkCommandProperty); set => SetValue(LinkCommandProperty, value); }

    public IntradefContent() => Spacing = 10;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BlocksProperty || change.Property == LinkCommandProperty) Build();
    }

    private void Build()
    {
        Children.Clear();
        foreach (var block in Blocks ?? [])
        {
            double size = 14;
            var weight = FontWeight.Normal;
            var color = Ink;
            var margin = new Thickness(0);
            switch (block.Kind)
            {
                case IntradefMarkup.BlockKind.Title: size = 24; weight = FontWeight.SemiBold; color = Navy; break;
                case IntradefMarkup.BlockKind.Subtitle: size = 17; weight = FontWeight.SemiBold; color = Navy; margin = new Thickness(0, 6, 0, 0); break;
                case IntradefMarkup.BlockKind.Bullet: margin = new Thickness(12, 0, 0, 0); break;
            }

            // Paragraphe en mots (les liens sont de vrais boutons, cliquables au clavier comme à la souris).
            var flow = new WrapPanel { Margin = margin };
            if (block.Kind == IntradefMarkup.BlockKind.Bullet)
                flow.Children.Add(new TextBlock { Text = "•  ", FontSize = size, Foreground = color });
            foreach (var span in block.Spans)
            {
                if (span.Link is { } address)
                {
                    var link = new Button
                    {
                        Content = new TextBlock { Text = span.Text, TextDecorations = TextDecorations.Underline, Foreground = LinkBrush, FontSize = size },
                        Command = LinkCommand, CommandParameter = address, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0),
                        Background = Brushes.Transparent, BorderThickness = new Thickness(0), MinHeight = 0, VerticalAlignment = VerticalAlignment.Bottom,
                        Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
                    };
                    ToolTip.SetTip(link, IntradefAddress.Display(address));
                    flow.Children.Add(link);
                    continue;
                }
                foreach (var word in span.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    flow.Children.Add(new TextBlock
                    {
                        Text = word + " ", FontSize = size, Foreground = color,
                        FontWeight = span.Bold ? FontWeight.Bold : weight, VerticalAlignment = VerticalAlignment.Bottom
                    });
            }
            Children.Add(flow);
        }
    }
}
