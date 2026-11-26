using BenchmarkDotNet.Attributes;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace EasyRabbitFlow.Benchmarks;

/// <summary>
/// One temporary run of 1,000 messages with a handler that does nothing, so the figures are the library's own cost
/// per message: publish to the temporary queue, delivery, deserialization, dispatch and acknowledgement. Each run
/// also opens its connection and declares its queue; that fixed cost is spread over the 1,000 messages.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 10)]
public class TemporaryRunBenchmarks
{
    private const int Messages = 1000;

    private ServiceProvider _services = null!;

    private IRabbitFlowTemporary _temporary = null!;

    private List<BenchEvent> _events = null!;

    [Params(200, 4096)]
    public int PayloadBytes { get; set; }

    [Params(10, 100)]
    public ushort PrefetchCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _services = BenchBroker.BuildServices();

        _temporary = _services.GetRequiredService<IRabbitFlowTemporary>();

        _events = Enumerable.Range(0, Messages).Select(_ => BenchEvent.Create(PayloadBytes)).ToList();
    }

    [GlobalCleanup]
    public async Task CleanupAsync() => await _services.DisposeAsync();

    [Benchmark(OperationsPerInvoke = Messages)]
    public async Task Run()
    {
        var result = await _temporary.RunAsync(
            _events,
            (_, _) => Task.CompletedTask,
            options: new RunTemporaryOptions { PrefetchCount = PrefetchCount });

        if (result.SucceededMessages != Messages)
        {
            throw new InvalidOperationException($"The run processed {result.SucceededMessages} of {Messages} messages.");
        }
    }
}

/// <summary>
/// Many short temporary runs at once, each with its own connection and queue: what a service does when several
/// requests start a small run at the same time. One operation is the whole wave of runs.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 10)]
public class ConcurrentTemporaryRunBenchmarks
{
    private const int MessagesPerRun = 10;

    private ServiceProvider _services = null!;

    private IRabbitFlowTemporary _temporary = null!;

    private List<BenchEvent> _events = null!;

    [Params(16, 64)]
    public int ConcurrentRuns { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _services = BenchBroker.BuildServices();

        _temporary = _services.GetRequiredService<IRabbitFlowTemporary>();

        _events = Enumerable.Range(0, MessagesPerRun).Select(_ => BenchEvent.Create(200)).ToList();
    }

    [GlobalCleanup]
    public async Task CleanupAsync() => await _services.DisposeAsync();

    [Benchmark]
    public async Task RunWave()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, ConcurrentRuns).Select(_ => _temporary.RunAsync(
            _events,
            (_, _) => Task.CompletedTask,
            options: new RunTemporaryOptions { PrefetchCount = 5 })));

        if (results.Any(r => r.SucceededMessages != MessagesPerRun))
        {
            throw new InvalidOperationException("A run of the wave did not process every message.");
        }
    }
}
