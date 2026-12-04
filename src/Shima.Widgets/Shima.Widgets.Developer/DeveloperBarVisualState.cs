namespace Shima.Widgets.Developer;

/// <summary>
/// Five semantic visual states rendered by the Developer Activity collapsed notch bar
/// and expanded top summary bar.
/// </summary>
public enum DeveloperBarVisualState
{
    Hidden,
    Idle,
    Working,
    Attention,
    Finished,
    ErrorFailed
}

public enum FinishedHoldPhase
{
    None = 0,
    Steady = 1,
    Blinking = 2,
    Collapsing = 3
}
