using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Veloce.Core.Localization;
using Veloce.Core.Models;

namespace Veloce.App.Views;

internal sealed class GameProfileEditorWindow : Window
{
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
        SizeToContent = SizeToContent.Height;
        Width = Math.Min(520, Math.Max(360, owner.ActualWidth - 24));
        MaxHeight = Math.Max(260, owner.ActualHeight - 20);
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "BgMainBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SourceInitialized += (_, _) => App.ApplyTitleBarTheme(this);

        var body = new StackPanel { Margin = new Thickness(20) };
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        body.Children.Add(new TextBlock { Text = gameName, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        string boostLabel = loc["Games_AutoBoost"];
        string restoreLabel = loc["Settings_AutoRestore"];
        string mouseAccelLabel = loc["Opt_MouseAcceleration"];
        string priorityLabel = Text("프로세스 우선순위", "Process priority");
        string powerLabel = Text("Windows 전원 계획", "Windows power plan");
        var boost = AddToggle(body, boostLabel, original.AutoBoost, "GameProfile.AutoBoost");
        var restore = AddToggle(body, restoreLabel, original.AutoRestore, "GameProfile.AutoRestore");
        var disableMouseAccel = AddToggle(body, mouseAccelLabel, original.DisableMouseAcceleration, "GameProfile.DisableMouseAcceleration");
        var priorities = new[]
        {
            new Option<ProcessPriorityLevel>(ProcessPriorityLevel.Unchanged, loc["Games_ProfileKeepCurrent"]),
            new Option<ProcessPriorityLevel>(ProcessPriorityLevel.Normal, loc["Priority_Normal"]),
            new Option<ProcessPriorityLevel>(ProcessPriorityLevel.AboveNormal, loc["Priority_AboveNormal"]),
            new Option<ProcessPriorityLevel>(ProcessPriorityLevel.High, loc["Priority_High"])
        };
        var priority = AddChoice(body, priorityLabel, priorities, original.Priority, "GameProfile.Priority");
        var powerOptions = new List<Option<string>>
        {
            new(GameProfile.KeepCurrentPowerPlan, loc["Games_ProfileKeepCurrent"])
        };
        foreach (var plan in plans.OrderBy(plan => plan.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var value = Guid.TryParse(original.PowerPlanGuid, out Guid previous) && previous == plan.Guid
                ? original.PowerPlanGuid : plan.Guid.ToString();
            powerOptions.Add(new(value, plan.Name));
        }
        if (!powerOptions.Any(option => option.Value == original.PowerPlanGuid))
            powerOptions.Add(new(original.PowerPlanGuid, Text("저장된 계획을 현재 사용할 수 없음", "Saved plan is unavailable")));
        var power = AddChoice(body, powerLabel, powerOptions, original.PowerPlanGuid, "GameProfile.PowerPlan");

        body.Children.Add(new TextBlock
        {
            Text = Text("저장할 변경 사항", "Review changes"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 16, 0, 4)
        });
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(preview, "GameProfile.Preview");
        body.Children.Add(preview);
        var note = new TextBlock
        {
            Text = Text("시스템 변경은 부스트 또는 복원 실행 시 적용되며 전역 설정을 따릅니다.",
                "System settings change when boost or restore runs, subject to global settings."),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(note);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "AccentRedBrush");
        body.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { IsCancel = true, Content = loc["Common_Cancel"], Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { IsDefault = true, Content = loc["Common_Save"] };
        save.SetResourceReference(StyleProperty, "PrimaryButton");
        AutomationProperties.SetAutomationId(save, "GameProfile.Save");
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        body.Children.Add(buttons);

        GameProfileSettings Draft() => new(boost.IsChecked == true, restore.IsChecked == true,
            (priority.SelectedItem as Option<ProcessPriorityLevel>)?.Value ?? original.Priority,
            (power.SelectedItem as Option<string>)?.Value ?? original.PowerPlanGuid,
            disableMouseAccel.IsChecked == true);

        string Enabled(bool value) => value ? Text("켜짐", "On") : Text("꺼짐", "Off");
        void UpdatePreview()
        {
            var draft = Draft();
            var changes = new List<string>();
            void Add<T>(string label, T before, T after, Func<T, string> display)
            {
                if (!EqualityComparer<T>.Default.Equals(before, after))
                    changes.Add($"{label} · {display(before)} → {display(after)}");
            }

            Add(boostLabel, original.AutoBoost, draft.AutoBoost, Enabled);
            Add(restoreLabel, original.AutoRestore, draft.AutoRestore, Enabled);
            Add(mouseAccelLabel, original.DisableMouseAcceleration, draft.DisableMouseAcceleration, Enabled);
            Add(priorityLabel, original.Priority, draft.Priority,
                value => priorities.FirstOrDefault(option => option.Value == value)?.Label ?? value.ToString());
            Add(powerLabel, original.PowerPlanGuid, draft.PowerPlanGuid,
                value => powerOptions.First(option => option.Value == value).Label);
            preview.Text = changes.Count == 0 ? Text("변경 사항 없음", "No changes") : string.Join(Environment.NewLine, changes);
            save.IsEnabled = changes.Count != 0;
        }

        boost.Checked += (_, _) => UpdatePreview();
        boost.Unchecked += (_, _) => UpdatePreview();
        restore.Checked += (_, _) => UpdatePreview();
        restore.Unchecked += (_, _) => UpdatePreview();
        disableMouseAccel.Checked += (_, _) => UpdatePreview();
        disableMouseAccel.Unchecked += (_, _) => UpdatePreview();
        priority.SelectionChanged += (_, _) => UpdatePreview();
        power.SelectionChanged += (_, _) => UpdatePreview();
        save.Click += (_, _) =>
        {
            var result = saveProfile(Draft());
            if (result == null) DialogResult = true;
            else
            {
                error.Text = result;
                error.Visibility = Visibility.Visible;
            }
        };
        Loaded += (_, _) => boost.Focus();
        UpdatePreview();
    }

    private static CheckBox AddToggle(Panel body, string label, bool value, string id)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 10, 0, 0) };
        AutomationProperties.SetAutomationId(box, id);
        body.Children.Add(box);
        return box;
    }

    private static ComboBox AddChoice<T>(Panel body, string label, IReadOnlyList<Option<T>> options, T selection, string id)
    {
        var caption = new Label { Content = label, Margin = new Thickness(0, 10, 0, 0) };
        caption.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var box = new ComboBox
        {
            ItemsSource = options, DisplayMemberPath = nameof(Option<T>.Label),
            SelectedItem = options.FirstOrDefault(option => EqualityComparer<T>.Default.Equals(option.Value, selection))
        };
        caption.Target = box;
        AutomationProperties.SetAutomationId(box, id);
        AutomationProperties.SetName(box, label);
        body.Children.Add(caption);
        body.Children.Add(box);
        return box;
    }
}
