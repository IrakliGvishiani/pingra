namespace Pingra.Application.Checks;

public interface IJitterSource
{
    /// <summary>A random number from -1 to 1 for Monitor.ScheduleNext.</summary>
    double Next();
}
