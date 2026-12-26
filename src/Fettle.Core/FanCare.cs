namespace Fettle.Core;

/// <summary>The fans of a laptop. Where there are two, they follow the same level.</summary>
public interface IFanControl
{
    /// <summary>The controller's present setting: <see cref="FanCare.Auto"/>, <see cref="FanCare.Full"/> or 1 to 7. Null when it does not answer.</summary>
    int? Level();
    bool SetLevel(int level);
    bool HasSecond { get; }
    /// <summary>The speeds worth offering on this model.</summary>
    IReadOnlyList<int> Levels { get; }
    double? ReadSecond();
}

public sealed record FanState(int Choice, bool Hot, bool Blind, bool Two, double? SecondRpm, string? Problem, IReadOnlyList<int> Levels);

/// <summary>
/// Keeps the fans at the chosen speed, and hands them back to the laptop whenever that could get too warm.
/// Never switches a fan off. Does not touch the controller at all until somebody chooses a speed.
/// </summary>
public sealed class FanCare(IFanControl fan)
{
    public const int Auto = 0, Full = 8, Highest = 7;
    /// <summary>From this temperature the laptop decides itself, until it has cooled down.</summary>
    public const double HotC = 85, CoolC = 70;

    private readonly object _gate = new();
    private int _choice, _unread, _failed, _still; private IReadOnlyList<int> _levels = fan.Levels; private bool _hot, _paused; private double? _second; private string? _problem;

    public bool Manual { get { lock (_gate) return _choice != Auto; } }
    public FanState State { get { lock (_gate) return new(_choice, _hot && _choice is > Auto and < Highest, _unread >= 3 && _choice is > Auto and < Highest, fan.HasSecond, _second, _problem, _levels); } }

    public void Set(int choice, double? temperature)
    {
        if (choice is < Auto or > Full) throw new ArgumentException("Unknown fan speed.");
        lock (_gate)
        {
            if (choice != Auto && !_levels.Contains(choice)) throw new InvalidOperationException("The fan stands still at this speed on this laptop, or it has none like it, so Fettle does not use it.");
            _problem = null; _failed = 0; _still = 0; _unread = temperature is null ? 3 : 0; _hot = temperature >= HotC;
            if (choice == Auto) { _choice = Auto; if (!Release()) throw new InvalidOperationException("The fan controller did not answer. Restart Windows to be sure the fans are automatic again."); return; }
            _choice = choice;
            if (Apply()) return;
            _choice = Auto; Release();
            throw new InvalidOperationException("The fan controller did not accept this. The fans stay automatic.");
        }
    }

    /// <summary>Call with every reading.</summary>
    /// <param name="rpm">The fan's speed, or null when it could not be read.</param>
    public void Tick(double? temperature, double? rpm = null)
    {
        lock (_gate)
        {
            _second = fan.HasSecond ? fan.ReadSecond() : null;
            _unread = temperature is null ? Math.Min(_unread + 1, 3) : 0;
            if (temperature >= HotC) _hot = true; else if (temperature <= CoolC) _hot = false;
            if (_choice == Auto || _paused) return;
            // On some models the slow levels stop the fan. Only the laptop itself may decide to do that.
            if (rpm is not null) _still = rpm == 0 && Wanted != Auto ? _still + 1 : 0;
            if (_still >= 5) // slowing down can look like standing still for some seconds
            {
                if (_choice < Highest) _levels = [.. _levels.Where(l => l > _choice)];
                Stop(_choice < Highest ? $"At speed {_choice} the fan stands still on this laptop, so it is automatic again. Choose a higher speed." : "The fan does not turn at this speed, so it is automatic again.");
                return;
            }
            if (Apply()) { _failed = 0; return; }
            if (++_failed < 3) return;
            Stop("The fan controller stopped answering, so the fans are automatic again.");
        }
    }

    /// <summary>Back to automatic, with the reason to show.</summary>
    /// <returns>False when the controller did not confirm it.</returns>
    public bool Stop(string? problem) { lock (_gate) { if (_choice == Auto) return true; _choice = Auto; _problem = problem; return Release(); } }

    /// <summary>While the laptop sleeps, the fans are its own.</summary>
    public bool Pause(bool on) { lock (_gate) { _paused = on; return !on || _choice == Auto || Release(); } }

    // The two fastest settings are never slower than what the laptop would choose, so only the others give way.
    private int Wanted => _choice < Highest && (_hot || _unread >= 3) ? Auto : _choice;
    // Writing only what differs also puts back a level that Windows or the firmware changed.
    private bool Apply() => fan.Level() is { } now && (now == Wanted || fan.SetLevel(Wanted));
    private bool Release() { for (var i = 0; i < 5; i++) if (fan.SetLevel(Auto)) return true; return false; }
}
