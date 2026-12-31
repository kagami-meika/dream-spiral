using System.ComponentModel;
using DreamSpiral.Core;

namespace DreamSpiral.Models;

public sealed class ArPlanRow : INotifyPropertyChanged
{
    private int _index;
    public int Index
    {
        get => _index;
        set
        {
            if (_index == value) return;
            _index = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Index)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RankLabel)));
        }
    }
    public string RankLabel => Index == 1 ? "#1 最优" : $"#{Index}";
    public string RouteSummary { get; init; } = "";
    public int Rounds { get; init; }
    public int Fields { get; init; }
    public int Cost { get; init; }
    public int TargetCount { get; init; }
    public AutoPlanRecord Record { get; init; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class WqAbilityRow : INotifyPropertyChanged
{
    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public int Id { get; init; }
    public string DisplayName { get; init; } = "";
    public string SubName { get; init; } = "";
    public string RankDisplay { get; init; } = "";
    public string Effect { get; init; } = "";
    public string SearchKey { get; init; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class WqTimelineRow
{
    public int Order { get; init; }
    public string AbilityName { get; init; } = "";
    public string RankDisplay { get; init; } = "";
    public int Jpos { get; init; }
    public int DistDraws { get; init; }
    public int ApproxStamina { get; init; }
    public string RateHint { get; init; } = "";
}
