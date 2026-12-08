using CommunityToolkit.Mvvm.ComponentModel;
using SE2CombatDirector.Contracts.Profiles;

namespace SE2CombatDirector.App.ViewModels;

/// <summary>
/// Shared base class for Combat Director section ViewModels providing navigation metadata,
/// suppression-safe loading, and unified <see cref="StatSettingViewModel"/> registration.
/// </summary>
public abstract class SettingsSectionViewModelBase : ObservableObject, ISectionPageViewModel
{
    private bool _isLoading;

    public event Action? Changed;

    public abstract string SectionKey { get; }

    public abstract string NavigationTitle { get; }

    public abstract string PageSubtitle { get; }

    public abstract string IconKey { get; }

    public virtual string? StatusBadgeText => null;

    public virtual bool IsStatusBadgeActive => !string.IsNullOrWhiteSpace(StatusBadgeText);

    protected bool IsLoading => _isLoading;

    protected StatSettingViewModel RegisterStat(
        string label,
        string unit,
        string description,
        StatSetting initialSetting,
        double sliderMin,
        double sliderMax,
        double tickStep = 1.0,
        double hardMin = 0.0,
        double? hardMax = null,
        bool isInteger = false,
        int decimalPlaces = 2,
        bool allowRandomize = true)
    {
        var vm = new StatSettingViewModel(
            label,
            unit,
            description,
            initialSetting,
            sliderMin,
            sliderMax,
            tickStep,
            hardMin,
            hardMax,
            isInteger,
            decimalPlaces,
            allowRandomize);
        vm.Changed += RaiseChanged;
        return vm;
    }

    protected StatSettingViewModel RegisterFixedStat(
        string label,
        string unit,
        string description,
        double initialValue,
        double sliderMin,
        double sliderMax,
        double tickStep = 1.0,
        double hardMin = 0.0,
        double? hardMax = null,
        bool isInteger = false,
        int decimalPlaces = 2,
        Action<double>? onValueChanged = null)
    {
        var vm = new StatSettingViewModel(
            label,
            unit,
            description,
            StatSetting.Fixed(initialValue),
            sliderMin,
            sliderMax,
            tickStep,
            hardMin,
            hardMax,
            isInteger,
            decimalPlaces,
            allowRandomize: false);

        vm.Changed += () =>
        {
            onValueChanged?.Invoke(vm.Value);
            RaiseChanged();
        };

        return vm;
    }

    protected void RunWhileLoading(Action update)
    {
        var previous = _isLoading;
        _isLoading = true;
        try
        {
            update();
        }
        finally
        {
            _isLoading = previous;
        }

        if (!_isLoading)
        {
            NotifyStatusBadgeChanged();
        }
    }

    protected bool SetSectionProperty<T>(ref T field, T newValue, string? propertyName = null)
    {
        if (!SetProperty(ref field, newValue, propertyName))
        {
            return false;
        }

        NotifyStatusBadgeChanged();
        RaiseChanged();
        return true;
    }

    protected void NotifyStatusBadgeChanged()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(IsStatusBadgeActive));
    }

    protected void RaiseChanged()
    {
        if (!_isLoading)
        {
            NotifyStatusBadgeChanged();
            Changed?.Invoke();
        }
    }
}
