using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.App.Views;

internal sealed class GameProfileEditorWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private sealed record Option<T>(T Value, string Label);

    public GameProfileEditorWindow(Window owner, string gameName, GameProfileSettings original,
        IReadOnlyCollection<(Guid Guid, string Name)> plans, Func<GameProfileSettings, string?> saveProfile)
    {
        var loc = LocalizationManager.Instance;
        bool korean = loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        string Text(string ko, string en) => korean ? ko : en;

        Owner = owner;
        Title = loc["Games_ProfileEdit"];
        AutomationProperties.SetAutomationId(this, "GameProfile.Editor");
        FontFamily = owner.FontFamily;
        Icon = owner.Icon;
        WindowStyle = WindowStyle.None;
        UseLayoutRounding = true;
        SizeToContent = SizeToContent.Height;
        double ownerWidth = double.IsFinite(owner.ActualWidth) && owner.ActualWidth > 0 ? owner.ActualWidth : 760;
        double ownerHeight = double.IsFinite(owner.ActualHeight) && owner.ActualHeight > 0 ? owner.ActualHeight : 500;
        Width = Math.Min(500, Math.Max(360, ownerWidth - 24));
        MaxHeight = Math.Max(260, ownerHeight - 20);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "BgMainBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 42,
            CornerRadius = new CornerRadius(12),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        SourceInitialized += (_, _) =>
        {
            App.ApplyTitleBarTheme(this);
            TryApplyRoundedCorners();
        };

        var shell = new Border { BorderThickness = new Thickness(1) };
        shell.SetResourceReference(Border.BackgroundProperty, "BgMainBrush");
        shell.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Custom Obsidian Precision Header Bar
        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(16, 0, 6, 0) };
        headerBorder.SetResourceReference(Border.BackgroundProperty, "BgSecondaryBrush");
        headerBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        var headerDock = new DockPanel { LastChildFill = true };
        var closeBtn = new Button
        {
            Content = "\uE8BB",
            Width = 34,
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center,
            IsCancel = false,
            ToolTip = loc["Common_Cancel"]
        };
        closeBtn.SetResourceReference(StyleProperty, "WindowButton");
        WindowChrome.SetIsHitTestVisibleInChrome(closeBtn, true);
        AutomationProperties.SetName(closeBtn, loc["Common_Cancel"]);
        closeBtn.Click += (_, _) => Close();
        DockPanel.SetDock(closeBtn, Dock.Right);
        headerDock.Children.Add(closeBtn);

        var headerTitle = new TextBlock
        {
            Text = loc["Games_ProfileEdit"],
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

        // Scrollable Body
        var body = new StackPanel { Margin = new Thickness(20, 16, 20, 20) };
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = body
        };
        Grid.SetRow(scroll, 1);
        rootGrid.Children.Add(scroll);
        shell.Child = rootGrid;
        Content = shell;

        body.Children.Add(new TextBlock
        {
            Text = gameName,
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        string boostLabel = loc["Games_AutoBoost"], restoreLabel = loc["Settings_AutoRestore"],
            mouseAccelLabel = loc["Opt_MouseAcceleration"], priorityLabel = Text("프로세스 우선순위", "Process priority"),
            powerLabel = Text("Windows 전원 계획", "Windows power plan");

        // Toggle Switches Card (aligned with Settings & Performance views)
        var togglesCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 4, 14, 4) };
        togglesCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        togglesCard.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        var togglesStack = new StackPanel();
        togglesCard.Child = togglesStack;
        body.Children.Add(togglesCard);

        var boost = AddToggleRow(togglesStack, boostLabel, original.AutoBoost, "GameProfile.AutoBoost", addDivider: true);
        var restore = AddToggleRow(togglesStack, restoreLabel, original.AutoRestore, "GameProfile.AutoRestore", addDivider: true);
        var disableMouseAccel = AddToggleRow(togglesStack, mouseAccelLabel, original.DisableMouseAcceleration, "GameProfile.DisableMouseAcceleration", addDivider: false);

        Option<ProcessPriorityLevel>[] priorities =
        [
            new(ProcessPriorityLevel.Unchanged, loc["Games_ProfileKeepCurrent"]), new(ProcessPriorityLevel.Normal, loc["Priority_Normal"]),
            new(ProcessPriorityLevel.AboveNormal, loc["Priority_AboveNormal"]), new(ProcessPriorityLevel.High, loc["Priority_High"])
        ];
        var priority = AddChoice(body, priorityLabel, priorities, original.Priority, "GameProfile.Priority");

        var powerOptions = new List<Option<string>> { new(GameProfile.KeepCurrentPowerPlan, loc["Games_ProfileKeepCurrent"]) };
        foreach (var p in plans.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            powerOptions.Add(new(Guid.TryParse(original.PowerPlanGuid, out Guid prev) && prev == p.Guid ? original.PowerPlanGuid : p.Guid.ToString(), p.Name));
        if (!powerOptions.Any(o => o.Value == original.PowerPlanGuid))
            powerOptions.Add(new(original.PowerPlanGuid, Text("저장된 계획을 현재 사용할 수 없음", "Saved plan is unavailable")));
        var power = AddChoice(body, powerLabel, powerOptions, original.PowerPlanGuid, "GameProfile.PowerPlan");

        // Preview Card
        var previewCard = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 14, 0, 0) };
        previewCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        previewCard.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        var previewStack = new StackPanel();
        previewStack.Children.Add(new TextBlock
        {
            Text = Text("저장할 변경 사항", "Review changes"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var preview = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        preview.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(preview, "GameProfile.Preview");
        previewStack.Children.Add(preview);
        previewCard.Child = previewStack;
        body.Children.Add(previewCard);

        var note = new TextBlock
        {
            Text = Text("시스템 변경은 부스트 또는 복원 실행 시 적용되며 전역 설정을 따릅니다.", "System settings change when boost or restore runs, subject to global settings."),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        body.Children.Add(note);

        var error = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "AccentRedBrush");
        body.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { IsCancel = true, Content = loc["Common_Cancel"], Margin = new Thickness(0, 0, 8, 0), MinWidth = 76 };
        cancel.SetResourceReference(StyleProperty, "SecondaryButton");
        var save = new Button { IsDefault = true, Content = loc["Common_Save"], MinWidth = 76 };
        save.SetResourceReference(StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(save, "GameProfile.Save");
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        body.Children.Add(buttons);

        GameProfileSettings Draft() => new(boost.IsChecked == true, restore.IsChecked == true,
            (priority.SelectedItem as Option<ProcessPriorityLevel>)?.Value ?? original.Priority,
            (power.SelectedItem as Option<string>)?.Value ?? original.PowerPlanGuid, disableMouseAccel.IsChecked == true);

        string Enabled(bool v) => v ? Text("켜짐", "On") : Text("꺼짐", "Off");
        void UpdatePreview()
        {
            var draft = Draft();
            var changes = new List<string>();
            void Add<T>(string label, T before, T after, Func<T, string> disp)
            { if (!EqualityComparer<T>.Default.Equals(before, after)) changes.Add($"{label} · {disp(before)} → {disp(after)}"); }
            Add(boostLabel, original.AutoBoost, draft.AutoBoost, Enabled);
            Add(restoreLabel, original.AutoRestore, draft.AutoRestore, Enabled);
            Add(mouseAccelLabel, original.DisableMouseAcceleration, draft.DisableMouseAcceleration, Enabled);
            Add(priorityLabel, original.Priority, draft.Priority, v => priorities.FirstOrDefault(o => o.Value == v)?.Label ?? v.ToString());
            Add(powerLabel, original.PowerPlanGuid, draft.PowerPlanGuid, v => powerOptions.FirstOrDefault(o => o.Value == v)?.Label ?? v);
            preview.Text = changes.Count == 0 ? Text("변경 사항 없음", "No changes") : string.Join(Environment.NewLine, changes);
            save.IsEnabled = changes.Count != 0;
        }

        foreach (var cb in new[] { boost, restore, disableMouseAccel }) { cb.Checked += (_, _) => UpdatePreview(); cb.Unchecked += (_, _) => UpdatePreview(); }
        priority.SelectionChanged += (_, _) => UpdatePreview();
        power.SelectionChanged += (_, _) => UpdatePreview();
        save.Click += (_, _) => { if (saveProfile(Draft()) is { } err) { error.Text = err; error.Visibility = Visibility.Visible; } else DialogResult = true; };
        Loaded += (_, _) => boost.Focus();
        UpdatePreview();
    }

    private void TryApplyRoundedCorners()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int pref = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    private static CheckBox AddToggleRow(Panel container, string label, bool value, string id, bool addDivider)
    {
        var row = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 12, 0)
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(text, 0);
        row.Children.Add(text);

        var box = new CheckBox
        {
            IsChecked = value,
            VerticalAlignment = VerticalAlignment.Center
        };
        box.SetResourceReference(StyleProperty, "ToggleSwitch");
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);

        container.Children.Add(row);

        if (addDivider)
        {
            var divider = new Border { Height = 1 };
            divider.SetResourceReference(Border.BackgroundProperty, "BorderSubtleBrush");
            container.Children.Add(divider);
        }

        return box;
    }

    private static ComboBox AddChoice<T>(Panel body, string label, IReadOnlyList<Option<T>> options, T selection, string id)
    {
        var caption = new Label
        {
            Content = label,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(0, 0, 0, 6),
            Margin = new Thickness(0, 12, 0, 0)
        };
        caption.SetResourceReference(Control.ForegroundProperty, "TextSecondaryBrush");
        var box = new ComboBox
        {
            ItemsSource = options,
            DisplayMemberPath = nameof(Option<T>.Label),
            SelectedItem = options.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, selection))
        };
        box.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        caption.Target = box;
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        body.Children.Add(caption);
        body.Children.Add(box);
        return box;
    }
}
