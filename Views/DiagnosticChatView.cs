using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using IotExpertApp.ViewModels;

namespace IotExpertApp.Views;

public sealed class DiagnosticChatView : UserControl {
    public DiagnosticChatView() {
        Grid page = new Grid {
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RowSpacing = 12,
            Margin = new Thickness(0, 8)
        };

        Grid header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        header.Children.Add(new TextBlock {
            Text = "Консультация по стенду ESP32", FontSize = 22, FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        });
        Button restart = new Button { Content = "Новый диалог", VerticalAlignment = VerticalAlignment.Center };
        Bind(restart, Button.CommandProperty, nameof(DiagnosticChatViewModel.RestartCommand));
        Grid.SetColumn(restart, 1);
        header.Children.Add(restart);
        page.Children.Add(header);

        ItemsControl history = new ItemsControl {
            ItemTemplate = new FuncDataTemplate<DiagnosticChatEntry>((message, _) =>
                message is null ? new TextBlock() : CreateMessage(message))
        };
        Bind(history, ItemsControl.ItemsSourceProperty, nameof(DiagnosticChatViewModel.Messages));

        ScrollViewer scroll = new ScrollViewer {
            Content = history,
            Padding = new Thickness(0, 4, 0, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        history.Items.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
        scroll.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(scroll.ScrollToEnd, DispatcherPriority.Loaded);
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);

        StackPanel statusArea = new StackPanel { Spacing = 4 };
        TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        Bind(status, TextBlock.TextProperty, nameof(DiagnosticChatViewModel.StatusMessage));
        statusArea.Children.Add(status);
        ProgressBar progress = new ProgressBar { IsIndeterminate = true };
        Bind(progress, IsVisibleProperty, nameof(DiagnosticChatViewModel.IsBusy));
        statusArea.Children.Add(progress);
        Grid.SetRow(statusArea, 2);
        page.Children.Add(statusArea);

        Grid composer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        TextBox draft = new TextBox {
            PlaceholderText = "Сообщение", AcceptsReturn = true, MinLines = 2, MaxHeight = 120,
            TextWrapping = TextWrapping.Wrap
        };
        AutomationProperties.SetName(draft, "Сообщение");
        Bind(draft, TextBox.TextProperty, nameof(DiagnosticChatViewModel.Draft), BindingMode.TwoWay);
        Bind(draft, IsEnabledProperty, nameof(DiagnosticChatViewModel.IsConfigured));
        composer.Children.Add(draft);
        Button send = new Button { Content = "Отправить", MinHeight = 36, VerticalAlignment = VerticalAlignment.Bottom };
        Bind(send, Button.CommandProperty, nameof(DiagnosticChatViewModel.SendCommand));
        draft.AddHandler(KeyDownEvent, (_, args) => {
            if (args.Key != Key.Enter || args.KeyModifiers != KeyModifiers.None) return;
            if (send.Command is not { } command || !command.CanExecute(null)) return;
            args.Handled = true;
            command.Execute(null);
        }, RoutingStrategies.Tunnel);
        Grid.SetColumn(send, 1);
        composer.Children.Add(send);
        Grid.SetRow(composer, 3);
        page.Children.Add(composer);

        Content = page;
    }

    private static Border CreateMessage(DiagnosticChatEntry message) {
        StackPanel content = new StackPanel { Spacing = 4 };
        content.Children.Add(new TextBlock { Text = message.Author, FontWeight = FontWeight.SemiBold });
        content.Children.Add(new SelectableTextBlock { Text = message.Text, TextWrapping = TextWrapping.Wrap });
        Border bubble = new Border {
            Child = content, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(10),
            Margin = message.IsOperator ? new Thickness(36, 0, 0, 8) : new Thickness(0, 0, 36, 8),
            HorizontalAlignment = message.IsOperator ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            MaxWidth = 520
        };
        bubble.Bind(Border.BackgroundProperty, new DynamicResourceExtension("SystemControlBackgroundChromeMediumLowBrush"));
        return bubble;
    }

    private static void Bind(Control control, AvaloniaProperty property, string path, BindingMode mode = BindingMode.OneWay) =>
        control.Bind(property, new ReflectionBinding(path) { Mode = mode });
}
