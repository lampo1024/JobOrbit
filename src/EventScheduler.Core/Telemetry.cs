using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace EventScheduler;

public static class SchedulerTelemetry
{
    public const string Name = "EventScheduler";
    public static readonly ActivitySource ActivitySource = new(Name);
    public static readonly Meter Meter = new(Name, "1.0.0");
    internal static readonly Counter<long> Fired = Meter.CreateCounter<long>("scheduler.executions.created");
    internal static readonly Counter<long> Finished = Meter.CreateCounter<long>("scheduler.attempts.completed");
    internal static readonly Histogram<double> Delay = Meter.CreateHistogram<double>("scheduler.dispatch.delay", "ms");
    internal static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("scheduler.attempt.duration", "ms");
}
