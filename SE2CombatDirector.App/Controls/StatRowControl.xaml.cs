using System.Windows.Controls;

namespace SE2CombatDirector.App.Controls;

/// <summary>
/// Reusable control rendering a <see cref="ViewModels.StatSettingViewModel"/> as a fixed slider+input
/// plus an optional <c>Randomize</c> toggle that reveals Min/Max sliders and numeric boxes.
/// </summary>
public partial class StatRowControl : UserControl
{
    public StatRowControl()
    {
        InitializeComponent();
    }
}
