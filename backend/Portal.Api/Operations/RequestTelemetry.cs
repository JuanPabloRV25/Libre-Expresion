using System.Collections.Concurrent;

namespace Portal.Api.Operations;

public sealed class RequestTelemetry
{
    private readonly ConcurrentDictionary<string, Samples> routes = new();
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public void Record(string method, string? template, int status, double milliseconds)
    {
        var verb = method is "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS" ? method : "OTHER";
        var key = verb + " " + (template ?? "<unmatched>");
        if (routes.Count >= 128 && !routes.ContainsKey(key)) key = "<other>";
        routes.GetOrAdd(key, _ => new Samples()).Record(status, milliseconds);
    }

    public object Snapshot() => new
    {
        startedAt = StartedAt, samplePolicy = "Last 256 requests per route since process start; durations in milliseconds",
        routes = routes.OrderBy(item => item.Key).Select(item => item.Value.Snapshot(item.Key)).ToArray()
    };

    private sealed class Samples
    {
        private readonly object gate = new();
        private readonly double[] values = new double[256];
        private long requests, errors;
        public void Record(int status, double milliseconds)
        {
            lock (gate)
            {
                values[requests % values.Length] = milliseconds;
                requests++;
                if (status >= 500) errors++;
            }
        }

        public object Snapshot(string route)
        {
            lock (gate)
            {
                var sorted = values.Take((int)Math.Min(requests, values.Length)).Order().ToArray();
                return new
                {
                    route, totalRequests = requests, serverErrors = errors, sampleCount = sorted.Length,
                    p50Milliseconds = sorted.Length == 0 ? 0 : sorted[(int)Math.Ceiling(sorted.Length * .5) - 1],
                    p95Milliseconds = sorted.Length == 0 ? 0 : sorted[(int)Math.Ceiling(sorted.Length * .95) - 1]
                };
            }
        }
    }
}
