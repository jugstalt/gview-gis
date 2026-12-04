using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using Microsoft.Extensions.Logging;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// The progress of a node over the features of record sets (gview-pipe ADR 0049): a log line every 10 seconds with the number,
/// the share of the total when known, the rate and what the node does, a line at every new phase, and the total
/// at the end; and the same on the node in the editor while it runs, at most twice a second.
/// </summary>
internal sealed class GisProgress
{
    static public readonly TimeSpan LogInterval = TimeSpan.FromSeconds(10);

    private readonly IPipeNodeContext _context;
    private readonly string _what;
    private readonly long _started = Environment.TickCount64;
    private long _lastLog;
    private long _total = -1;
    private string? _phase;

    /// <param name="what">What happens to the features, e.g. "dissolved".</param>
    public GisProgress(IPipeNodeContext context, string what)
    {
        _context = context;
        _what = what;
        _lastLog = _started;
    }

    public long Count { get; private set; }

    /// <summary>The number of features when known, e.g. counted by the data source meanwhile.</summary>
    public long? Total
    {
        get => Interlocked.Read(ref _total) is var total and >= 0 ? total : null;
        set => Interlocked.Exchange(ref _total, value ?? -1);
    }

    /// <summary>More about the state for the log lines, e.g. the groups of a dissolve.</summary>
    public Func<string?>? Detail { get; set; }

    /// <summary>Counts the features of the sets in the background; the share appears once the number is there.</summary>
    public GisProgress CountInBackground(IReadOnlyList<PipeItem> sets, CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            if (await GisFeatureSets.CountAsync(_context, sets, cancellationToken) is { } total)
            {
                Total = total;
                _context.Logger.LogInformation("{Total:N0} features to go through", total);
            }
        }, cancellationToken);
        return this;
    }

    /// <summary>A new phase, e.g. waiting for the data source or uniting the last groups: logged at once.</summary>
    public void Phase(string text)
    {
        _phase = text;
        _context.Logger.LogInformation("{Phase}", text);
        Report();
    }

    public void Step()
    {
        if ((++Count & 255) == 0 && Environment.TickCount64 - _lastLog >= LogInterval.TotalMilliseconds)
        {
            Log();
        }
        else if ((Count & 255) == 0)
        {
            Report();
        }
    }

    public void Done()
    {
        _phase = null;
        Report();
        _context.Logger.LogInformation("{Count:N0} features {What} in {Seconds:N1} s", Count, _what, Seconds);
    }

    private double Seconds => (Environment.TickCount64 - _started) / 1000.0;

    /// <summary>The text of the progress: count, share, rate, phase and detail.</summary>
    public string Text
    {
        get
        {
            var share = Total is > 0 and var total ? $" of {total:N0} ({100.0 * Count / total:N0} %)" : "";
            var rate = Seconds > 0 ? $", {Count / Seconds:N0}/s" : "";
            var detail = Detail?.Invoke() is { Length: > 0 } text ? $", {text}" : "";
            var phase = _phase is null ? "" : $" - {_phase}";
            return $"{Count:N0}{share} features {_what}{rate}{detail}{phase}";
        }
    }

    private void Log()
    {
        _lastLog = Environment.TickCount64;
        _context.Logger.LogInformation("{Progress}", Text);
        Report();
    }

    /// <summary>The bar on the node in the editor (gview-pipe ADR 0048): the numbers, and the detail and phase as text.</summary>
    private void Report()
    {
        var text = string.Join(" · ", new[] { Detail?.Invoke(), _phase }.Where(t => !string.IsNullOrWhiteSpace(t)));
        _context.ReportProgress(new PipeNodeProgress(Count, Total, text.Length > 0 ? text : _what));
    }
}
