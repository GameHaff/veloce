using System.Windows;
using System.Windows.Input;
using Veloce.App.Views;
using Veloce.Core.Models;
using Veloce.GameDetection;
using Veloce.Optimization.Optimizers;

namespace Veloce.App.ViewModels;

public partial class MainViewModel
{
    private ICommand? _editGameProfileCommand;
    public ICommand EditGameProfileCommand => _editGameProfileCommand ??= new RelayCommand<GameProfile>(EditGameProfile);

    private void EditGameProfile(GameProfile? profile)
    {
        if (profile == null || _gameRepo is not { } repository || Application.Current?.MainWindow is not { } owner)
            return;

        bool korean = Loc.CurrentLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
        var original = GameProfileSettings.From(profile);
        var editor = new GameProfileEditorWindow(owner, profile.Name, original, PowerPlanOptimizer.EnumerateAllSchemes(),
            candidate =>
            {
                bool activeForProfile;
                lock (_sessionStateLock)
                    activeForProfile = _gameSessions.Values.Any(session => session.Session.ProfileId == profile.Id);
                if (activeForProfile)
                    return korean ? "게임을 종료한 뒤 프로필을 저장하세요." : "End the game session before saving this profile.";

                return repository.TryUpdateSettings(profile.Id, original, candidate) switch
                {
                    GameProfileUpdateResult.Updated => null,
                    GameProfileUpdateResult.StorageFailed => korean
                        ? "프로필을 저장하지 못했습니다. 폴더 접근 권한을 확인한 뒤 다시 시도하세요."
                        : "Could not save the profile. Check access to the settings folder and try again.",
                    _ => korean ? "프로필 목록이 변경되었습니다. 창을 닫고 다시 열어 주세요."
                        : "The profile list changed. Close this window and open the editor again."
                };
            });

        if (editor.ShowDialog() != true) return;
        ReloadGameProfiles();
        AddLog(korean ? $"{profile.Name} 프로필 설정 저장" : $"Saved profile settings for {profile.Name}");
    }
}
