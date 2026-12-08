using System.ComponentModel;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// Navigation metadata contract implemented by each Combat Director configuration section ViewModel.
/// </summary>
public interface ISectionPageViewModel : INotifyPropertyChanged
{
    string SectionKey { get; }

    string NavigationTitle { get; }

    string PageSubtitle { get; }

    string IconKey { get; }

    string? StatusBadgeText { get; }

    bool IsStatusBadgeActive { get; }
}
