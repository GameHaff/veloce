using System.Windows;
using System.Windows.Controls;
using Veloce.App.Controls;

namespace Veloce.App.Views
{
    public partial class SnapshotsView : UserControl
    {
        public SnapshotsView()
        {
            InitializeComponent();
        }

        private void OnSessionVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (args.NewValue is true && sender is FrameworkElement details)
                StateTransition.FadeIn(details);
        }
    }
}
