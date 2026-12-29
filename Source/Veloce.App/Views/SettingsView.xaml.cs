using System.Windows;
using System.Windows.Controls;
using Veloce.App.Controls;
using Veloce.App.ViewModels;

namespace Veloce.App.Views
{
    public partial class SettingsView : UserControl
    {
        public SettingsView()
        {
            InitializeComponent();
        }

        private void OnSettingsControlChanged(object sender, RoutedEventArgs e)
        {
            if (DataContext is MainViewModel vm)
            {
                vm.RefreshUnsavedSettingsState();
            }
            Motion.PulseParentCard(sender as DependencyObject);
        }
    }
}
