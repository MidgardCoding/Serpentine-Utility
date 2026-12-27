using System.ComponentModel;
using System.Runtime.CompilerServices;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Controls;

/// <summary>Live state consumed by GamepadVisual; raises notifications on every telemetry update.</summary>
public sealed class GamepadVisualState : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private ControllerPreset _preset = ControllerPreset.Xbox;
    private double _leftThumbX, _leftThumbY, _rightThumbX, _rightThumbY;
    private double _leftTrigger, _rightTrigger;
    private bool _dPadUp, _dPadDown, _dPadLeft, _dPadRight;
    private bool _leftShoulder, _rightShoulder, _leftThumbClick, _rightThumbClick;
    private bool _backView, _startMenu, _guide;
    private bool _buttonA, _buttonB, _buttonX, _buttonY;

    public ControllerPreset Preset { get => _preset; set => Set(ref _preset, value); }
    public double LeftThumbX { get => _leftThumbX; set => Set(ref _leftThumbX, value); }
    public double LeftThumbY { get => _leftThumbY; set => Set(ref _leftThumbY, value); }
    public double RightThumbX { get => _rightThumbX; set => Set(ref _rightThumbX, value); }
    public double RightThumbY { get => _rightThumbY; set => Set(ref _rightThumbY, value); }
    public double LeftTrigger { get => _leftTrigger; set => Set(ref _leftTrigger, value); }
    public double RightTrigger { get => _rightTrigger; set => Set(ref _rightTrigger, value); }
    public bool DPadUp { get => _dPadUp; set => Set(ref _dPadUp, value); }
    public bool DPadDown { get => _dPadDown; set => Set(ref _dPadDown, value); }
    public bool DPadLeft { get => _dPadLeft; set => Set(ref _dPadLeft, value); }
    public bool DPadRight { get => _dPadRight; set => Set(ref _dPadRight, value); }
    public bool LeftShoulder { get => _leftShoulder; set => Set(ref _leftShoulder, value); }
    public bool RightShoulder { get => _rightShoulder; set => Set(ref _rightShoulder, value); }
    public bool LeftThumbClick { get => _leftThumbClick; set => Set(ref _leftThumbClick, value); }
    public bool RightThumbClick { get => _rightThumbClick; set => Set(ref _rightThumbClick, value); }
    public bool BackView { get => _backView; set => Set(ref _backView, value); }
    public bool StartMenu { get => _startMenu; set => Set(ref _startMenu, value); }
    public bool Guide { get => _guide; set => Set(ref _guide, value); }
    public bool ButtonA { get => _buttonA; set => Set(ref _buttonA, value); }
    public bool ButtonB { get => _buttonB; set => Set(ref _buttonB, value); }
    public bool ButtonX { get => _buttonX; set => Set(ref _buttonX, value); }
    public bool ButtonY { get => _buttonY; set => Set(ref _buttonY, value); }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value) && typeof(T) != typeof(double)) return false;
        if (typeof(T) == typeof(double) && Math.Abs(Convert.ToDouble(field) - Convert.ToDouble(value)) < 0.0005) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}
