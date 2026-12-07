using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Recovery;

namespace Veloce.App.Controls;

public sealed class ConfirmButton : Button
{
    public static readonly DependencyProperty PromptProperty = DependencyProperty.Register(
        nameof(Prompt), typeof(string), typeof(ConfirmButton));

    public static readonly DependencyProperty OfferRestorePointProperty = DependencyProperty.Register(
        nameof(OfferRestorePoint), typeof(bool), typeof(ConfirmButton), new PropertyMetadata(false));

    public static readonly DependencyProperty RestorePointDescriptionProperty = DependencyProperty.Register(
        nameof(RestorePointDescription), typeof(string), typeof(ConfirmButton),
        new PropertyMetadata("Veloce System Checkpoint"));

    public string Prompt
    {
        get => (string)GetValue(PromptProperty);
        set => SetValue(PromptProperty, value);
    }

    public bool OfferRestorePoint
    {
        get => (bool)GetValue(OfferRestorePointProperty);
        set => SetValue(OfferRestorePointProperty, value);
    }

    public string RestorePointDescription
    {
        get => (string)GetValue(RestorePointDescriptionProperty);
        set => SetValue(RestorePointDescriptionProperty, value);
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
            Width = 440,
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
            MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 10, 0, 0),
            Content = new TextBlock
            {
                Text = Prompt,
                TextWrapping = TextWrapping.Wrap
            }
        });

        CheckBox? rpCheckbox = null;
        TextBlock? rpStatus = null;
        if (OfferRestorePoint)
        {
            rpCheckbox = new CheckBox
            {
                Content = loc["RestorePoint_ModalCheck"],
                IsChecked = false,
                Margin = new Thickness(0, 12, 0, 0)
            };
            body.Children.Add(rpCheckbox);

            rpStatus = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                FontSize = 11,
                Visibility = Visibility.Collapsed
            };
            rpStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentOrangeBrush");
            body.Children.Add(rpStatus);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        var cancel = new Button
        {
            Content = loc["Common_Cancel"],
            IsCancel = true,
            IsDefault = true,
            Margin = new Thickness(0, 0, 8, 0)
        };
        var confirm = new Button { Content = loc["Ui_ConfirmAction"] };
        confirm.SetResourceReference(StyleProperty, "PrimaryButton");

        confirm.Click += async (_, _) =>
        {
            if (rpCheckbox?.IsChecked == true && rpStatus != null)
            {
                confirm.IsEnabled = false;
                cancel.IsEnabled = false;
                rpCheckbox.IsEnabled = false;
                rpStatus.Text = loc["RestorePoint_Creating"];
                rpStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentCyanBrush");
                rpStatus.Visibility = Visibility.Visible;

                try
                {
                    var rpResult = await new SystemRestorePointService()
                        .CreateRestorePointAsync(RestorePointDescription);

                    if (rpResult.Outcome == RestorePointOutcome.Created)
                    {
                        dialog.DialogResult = true;
                        return;
                    }

                    // Graceful fallback: surface the warning/disabled reason and let user continue cleanly.
                    rpStatus.Text = rpResult.Message;
                    rpStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentOrangeBrush");
                    rpCheckbox.IsChecked = false;
                }
                finally
                {
                    confirm.IsEnabled = true;
                    cancel.IsEnabled = true;
                    if (rpCheckbox != null) rpCheckbox.IsEnabled = true;
                }
                return;
            }

            dialog.DialogResult = true;
        };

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
