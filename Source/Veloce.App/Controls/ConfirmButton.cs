using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Core.Recovery;

namespace Veloce.App.Controls;

public sealed class ConfirmButton : Button
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static readonly DependencyProperty PromptProperty = DependencyProperty.Register(nameof(Prompt), typeof(string), typeof(ConfirmButton));
    public static readonly DependencyProperty OfferRestorePointProperty = DependencyProperty.Register(nameof(OfferRestorePoint), typeof(bool), typeof(ConfirmButton), new PropertyMetadata(false));
    public static readonly DependencyProperty RestorePointDescriptionProperty = DependencyProperty.Register(nameof(RestorePointDescription), typeof(string), typeof(ConfirmButton), new PropertyMetadata("Veloce System Checkpoint"));

    public string Prompt { get => (string)GetValue(PromptProperty); set => SetValue(PromptProperty, value); }
    public bool OfferRestorePoint { get => (bool)GetValue(OfferRestorePointProperty); set => SetValue(OfferRestorePointProperty, value); }
    public string RestorePointDescription { get => (string)GetValue(RestorePointDescriptionProperty); set => SetValue(RestorePointDescriptionProperty, value); }

    protected override void OnClick()
    {
        var owner = Window.GetWindow(this);
        if (owner is null || Command?.CanExecute(CommandParameter) != true) return;

        var loc = LocalizationManager.Instance;
        var title = loc["Ui_ConfirmTitle"];
        double dialogWidth = owner.ActualWidth > 360 ? Math.Min(440, owner.ActualWidth - 40) : 440;
        double dialogMaxHeight = owner.ActualHeight > 200 ? owner.ActualHeight : 500;
        var dialog = new Window
        {
            Owner = owner,
            Title = title,
            SizeToContent = SizeToContent.Height,
            Width = dialogWidth,
            MaxHeight = dialogMaxHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            UseLayoutRounding = true,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Icon = owner.Icon,
            FontFamily = owner.FontFamily
        };
        dialog.SetResourceReference(BackgroundProperty, "BgMainBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        WindowChrome.SetWindowChrome(dialog, new WindowChrome
        {
            CaptionHeight = 40,
            CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        var shell = new Border { BorderThickness = new Thickness(1) };
        shell.SetResourceReference(Border.BackgroundProperty, "BgMainBrush");
        shell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 0, 6, 0) };
        headerBorder.SetResourceReference(Border.BackgroundProperty, "BgSecondaryBrush");
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var headerDock = new DockPanel { LastChildFill = true };
        var closeBtn = new Button
        {
            Content = "\uE8BB",
            Width = 32,
            Height = 30,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = loc["Common_Cancel"]
        };
        closeBtn.SetResourceReference(StyleProperty, "WindowButton");
        WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        AutomationProperties.SetName(closeBtn, loc["Common_Cancel"]);
        closeBtn.Click += (_, _) => dialog.Close();
        DockPanel.SetDock(closeBtn, Dock.Right);
        headerDock.Children.Add(closeBtn);

        var headerTitle = new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        headerTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        headerDock.Children.Add(headerTitle);
        headerBorder.Child = headerDock;
        Grid.SetRow(headerBorder, 0);
        rootGrid.Children.Add(headerBorder);

        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 20) };
        var promptText = new TextBlock { Text = Prompt, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        promptText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 240,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = promptText
        });

        CheckBox? rpCheckbox = null;
        TextBlock? rpStatus = null;
        if (OfferRestorePoint)
        {
            rpCheckbox = new CheckBox
            {
                Content = new TextBlock { Text = loc["RestorePoint_ModalCheck"], TextWrapping = TextWrapping.Wrap },
                IsChecked = false,
                Margin = new Thickness(0, 12, 0, 0)
            };
            rpStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 12, Visibility = Visibility.Collapsed };
            rpStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentOrangeBrush");
            body.Children.Add(rpCheckbox);
            body.Children.Add(rpStatus);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = loc["Common_Cancel"], IsCancel = true, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), MinWidth = 76 };
        cancel.SetResourceReference(StyleProperty, "SecondaryButton");
        var confirm = new Button { Content = loc["Ui_ConfirmAction"], MinWidth = 76 };
        confirm.SetResourceReference(StyleProperty, "PrimaryButton");

        bool closed = false;
        dialog.Closed += (_, _) => closed = true;
        confirm.Click += async (_, _) =>
        {
            if (rpCheckbox?.IsChecked != true || rpStatus == null) { if (!closed) dialog.DialogResult = true; return; }
            confirm.IsEnabled = cancel.IsEnabled = rpCheckbox.IsEnabled = false;
            rpStatus.Text = loc["RestorePoint_Creating"];
            rpStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentCyanBrush");
            rpStatus.Visibility = Visibility.Visible;
            try
            {
                var rp = await new SystemRestorePointService().CreateRestorePointAsync(RestorePointDescription);
                if (closed) return;
                if (rp.Outcome == RestorePointOutcome.Created) { dialog.DialogResult = true; return; }
                rpStatus.Text = rp.Message;
                rpStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentOrangeBrush");
                rpCheckbox.IsChecked = false;
            }
            finally { if (!closed) { confirm.IsEnabled = cancel.IsEnabled = rpCheckbox.IsEnabled = true; } }
        };

        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        body.Children.Add(buttons);

        Grid.SetRow(body, 1);
        rootGrid.Children.Add(body);
        shell.Child = rootGrid;
        dialog.Content = shell;
        AutomationProperties.SetName(dialog, title);
        dialog.SourceInitialized += (_, _) =>
        {
            App.ApplyTitleBarTheme(dialog);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(dialog).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int pref = DWMWCP_ROUND;
                    _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        };
        dialog.Loaded += (_, _) => cancel.Focus();
        if (dialog.ShowDialog() == true && Command?.CanExecute(CommandParameter) == true) base.OnClick();
    }
}
