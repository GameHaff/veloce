using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Veloce.Core.Localization;

namespace Veloce.App.Controls;

public sealed class ConfirmButton : Button
{
    public static readonly DependencyProperty PromptProperty = DependencyProperty.Register(
        nameof(Prompt), typeof(string), typeof(ConfirmButton));

    public string Prompt
    {
        get => (string)GetValue(PromptProperty);
        set => SetValue(PromptProperty, value);
    }

    protected override void OnClick()
    {
        var owner = Window.GetWindow(this);
        if (owner is null || Command?.CanExecute(CommandParameter) != true) return;

        var loc = LocalizationManager.Instance;
        var title = loc["Ui_ConfirmTitle"];
        var dialog = new Window
        {
            Owner = owner,
            Title = title,
            SizeToContent = SizeToContent.Height,
            Width = 418,
            MaxHeight = owner.ActualHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Icon = owner.Icon,
            FontFamily = owner.FontFamily
        };
        dialog.SetResourceReference(BackgroundProperty, "BgMainBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 280,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 10, 0, 0),
            Content = new TextBlock
            {
                Text = Prompt,
                TextWrapping = TextWrapping.Wrap
            }
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = loc["Common_Cancel"], IsCancel = true, IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0) };
        var confirm = new Button { Content = loc["Ui_ConfirmAction"] };
        confirm.SetResourceReference(StyleProperty, "PrimaryButton");
        confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        body.Children.Add(buttons);

        dialog.Content = body;
        AutomationProperties.SetName(dialog, title);
        dialog.SourceInitialized += (_, _) => App.ApplyTitleBarTheme(dialog);
        dialog.Loaded += (_, _) => cancel.Focus();
        if (dialog.ShowDialog() == true && Command.CanExecute(CommandParameter))
            base.OnClick();
    }
}
