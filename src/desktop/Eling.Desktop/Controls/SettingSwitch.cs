using System;
using Avalonia.Controls.Primitives;

namespace Eling.Desktop.Controls;

/// <summary>
/// An on/off switch that only asks for a change: clicking runs its command, and the shown
/// state follows the bound value. A change the backend refuses therefore never looks applied.
/// </summary>
public sealed class SettingSwitch : ToggleButton
{
    protected override Type StyleKeyOverride => typeof(SettingSwitch);

    protected override void Toggle()
    {
        // The bound value moves the switch.
    }
}
