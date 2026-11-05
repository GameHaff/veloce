using System;
using Veloce.Core.Configuration;
using Veloce.Core.Localization;
using Veloce.Core.Models;
using Veloce.Optimization;

namespace Veloce.App.ViewModels
{
    /// <summary>One row of the Boost screen's plan: an optimizer, its switch, and what a boost will do with it.</summary>
    public class BoostPlanItem : ViewModelBase
    {
        private readonly Action<BoostPlanItem, bool> _onToggled;
        private BoostItemState _state;
        private string _currentValue = string.Empty;

        public BoostPlanItem(IOptimizer optimizer, Action<BoostPlanItem, bool> onToggled)
        {
            Optimizer = optimizer;
            _onToggled = onToggled;
        }

        public IOptimizer Optimizer { get; }
        public string Id => Optimizer.Id;
        public string Name => Optimizer.Name;
        public string Description => Optimizer.Description;
        public OptimizationRiskLevel RiskLevel => Optimizer.RiskLevel;
        public string RiskDisplay => LocalizationManager.Instance[$"Risk_{RiskLevel}"];
        public bool CanToggle => BoostPolicy.CanToggle(Id);

        public bool IsEnabled
        {
            get => BoostPolicy.IsEnabled(Id, ConfigurationManager.Current);
            set
            {
                if (!CanToggle || value == IsEnabled) return;
                _onToggled(this, value);
                OnPropertyChanged();
            }
        }

        public BoostItemState State
        {
            get => _state;
            private set
            {
                if (SetProperty(ref _state, value))
                {
                    OnPropertyChanged(nameof(StateDisplay));
                    OnPropertyChanged(nameof(WillApply));
                }
            }
        }

        public bool WillApply => State == BoostItemState.Apply;

        public string StateDisplay => LocalizationManager.Instance[State switch
        {
            BoostItemState.Apply => "Boost_Plan_State_Apply",
            BoostItemState.DisabledByUser => "Boost_Plan_State_Disabled",
            _ => "Boost_Plan_State_Profile"
        }];

        /// <summary>Value read from the system ("current: High performance"), empty until checked.</summary>
        public string CurrentValue
        {
            get => _currentValue;
            set
            {
                if (SetProperty(ref _currentValue, value)) OnPropertyChanged(nameof(HasCurrentValue));
            }
        }

        public bool HasCurrentValue => !string.IsNullOrWhiteSpace(CurrentValue);

        public void Refresh(PerformanceProfileType profile)
        {
            State = BoostPolicy.GetState(Id, RiskLevel, profile, ConfigurationManager.Current);
            OnPropertyChanged(nameof(IsEnabled));
        }

        /// <summary>Re-reads every localized text (language switch).</summary>
        public void RefreshTexts()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Description));
            OnPropertyChanged(nameof(RiskDisplay));
            OnPropertyChanged(nameof(StateDisplay));
        }
    }
}
