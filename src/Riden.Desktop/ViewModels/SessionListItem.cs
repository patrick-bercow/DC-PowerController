using System.ComponentModel;
using System.Runtime.CompilerServices;
using Riden.Core.Sessions;

namespace Riden.Desktop.ViewModels;

public sealed class SessionListItem : INotifyPropertyChanged
{
    private string _name = "";
    private string _subtitle = "";
    private string _timeText = "";
    private string _samplesText = "";

    public Guid? Id { get; init; }
    public bool IsLive => Id is null;

    public string Name { get => _name; set => SetField(ref _name, value); }
    public string Subtitle { get => _subtitle; set => SetField(ref _subtitle, value); }
    public string TimeText { get => _timeText; set => SetField(ref _timeText, value); }
    public string SamplesText { get => _samplesText; set => SetField(ref _samplesText, value); }

    public static SessionListItem FromSummary(SessionSummary summary) => new()
    {
        Id = summary.Id,
        Name = summary.Name,
        Subtitle = $"{summary.DeviceName} · SN {summary.SerialNumber}",
        TimeText = summary.StartedAt.LocalDateTime.ToString("MM-dd HH:mm"),
        SamplesText = $"{summary.SampleCount} 点",
    };

    public static SessionListItem FromLive(SessionRecord session) => new()
    {
        Id = null,
        Name = session.Name,
        Subtitle = $"{session.DeviceName} · SN {session.SerialNumber}",
        TimeText = session.StartedAt.LocalDateTime.ToString("MM-dd HH:mm"),
        SamplesText = $"{session.Samples.Count} 点",
    };

    public void UpdateFromLive(SessionRecord session)
    {
        Name = session.Name;
        Subtitle = $"{session.DeviceName} · SN {session.SerialNumber}";
        TimeText = session.StartedAt.LocalDateTime.ToString("MM-dd HH:mm");
        SamplesText = $"{session.Samples.Count} 点";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
