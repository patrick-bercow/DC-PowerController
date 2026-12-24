using System.ComponentModel;
using System.Runtime.CompilerServices;
using Riden.Core.Models;

namespace Riden.Desktop.ViewModels;

public sealed class ProgramStepViewModel : INotifyPropertyChanged
{
    private double _voltage;
    private double _current;
    private int _delayMilliseconds;
    private ProgramStepState _state = ProgramStepState.Pending;

    public ProgramStepViewModel(int number, double voltage, double current, int delayMilliseconds)
    {
        Number = number;
        _voltage = voltage;
        _current = current;
        _delayMilliseconds = delayMilliseconds;
    }

    public int Number { get; set; }

    public double Voltage
    {
        get => _voltage;
        set => SetField(ref _voltage, value);
    }

    public double Current
    {
        get => _current;
        set => SetField(ref _current, value);
    }

    public int DelayMilliseconds
    {
        get => _delayMilliseconds;
        set => SetField(ref _delayMilliseconds, value);
    }

    public string StateText => State switch
    {
        ProgramStepState.Running => "运行中",
        ProgramStepState.Completed => "已完成",
        ProgramStepState.Stopped => "已停止",
        _ => "待执行",
    };

    public ProgramStepState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
        }
    }

    public void SetState(ProgramStepState state) => State = state;

    public ProgramStep ToModel()
        => new(Number, Math.Clamp(Voltage, 0, 61), Math.Clamp(Current, 0, 30.1), Math.Clamp(DelayMilliseconds, 0, 3_600_000));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnPropertyChanged(propertyName);
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class SampleRow
{
    public int Number { get; init; }
    public string TimeText { get; init; } = "";
    public string VoltageText { get; init; } = "";
    public string CurrentText { get; init; } = "";
    public string PowerText { get; init; } = "";
    public string SetVoltageText { get; init; } = "";
    public string SetCurrentText { get; init; } = "";
    public string TemperatureText { get; init; } = "";
    public string ModeText { get; init; } = "";
    public string OutputText { get; init; } = "";

    public static SampleRow From(SampleRecord r)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        return new SampleRow
        {
            Number = r.ReadNumber,
            TimeText = r.Timestamp.LocalDateTime.ToString("HH:mm:ss", inv),
            VoltageText = r.OutputVoltage.ToString("F3", inv),
            CurrentText = r.OutputCurrent.ToString("F4", inv),
            PowerText = r.OutputPower.ToString("F3", inv),
            SetVoltageText = r.SetVoltage.ToString("F3", inv),
            SetCurrentText = r.SetCurrent.ToString("F4", inv),
            TemperatureText = r.SystemTemperatureC.ToString("F0", inv) + " °C",
            ModeText = r.Regulation == RegulationMode.ConstantCurrent ? "CC" : r.Regulation == RegulationMode.ConstantVoltage ? "CV" : "—",
            OutputText = r.OutputEnabled ? "开" : "关",
        };
    }
}

public sealed record WireLogItem(string TimeText, string Direction, string Message)
{
    public string DisplayText => $"[{TimeText}] {Direction,-4}  {Message}";
}
