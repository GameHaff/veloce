using System.ComponentModel;

namespace Veloce.Core.Models
{
    /// <summary>
    /// Base for list items whose display texts depend on the UI language. After the texts are
    /// refilled, <see cref="NotifyAllChanged"/> makes WPF re-read every binding on the item, so the
    /// existing rows update in place. Rebuilding the list instead regenerated the row containers,
    /// and UI Automation (screen readers) kept reading the old rows' texts.
    /// </summary>
    public abstract class ObservableItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Signals that every property may have changed (empty property name).</summary>
        public void NotifyAllChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

        protected void OnPropertyChanged(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
