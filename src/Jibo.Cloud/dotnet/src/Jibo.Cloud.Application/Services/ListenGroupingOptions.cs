namespace Jibo.Cloud.Application.Services;

/// <summary>One "Hey Jibo" heard by several robots in a room is transcribed once and shared (OpenJibo:Listen:Grouping).</summary>
public sealed class ListenGroupingOptions
{
    public bool Enabled { get; set; } = true;
    public int MinimumRobots { get; set; } = 3;

    /// <summary>
    /// A robot joins when it starts within the first value of the group's 1st robot, OR the second value of the
    /// 2nd, and so on. Null means <see cref="DefaultWindowsMs"/>: the config binder appends to a preset array.
    /// </summary>
    public int[]? WindowsMs { get; set; }

    public static readonly int[] DefaultWindowsMs = [240, 120, 60, 30, 15];
}
