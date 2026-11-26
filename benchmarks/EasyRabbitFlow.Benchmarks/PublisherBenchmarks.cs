using BenchmarkDotNet.Attributes;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace EasyRabbitFlow.Benchmarks;

public sealed class BenchEvent
{
    public string Id { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    public static BenchEvent Create(int payloadBytes) => new BenchEvent { Id = Guid.NewGuid().ToString("N"), Payload = new string('x', payloadBytes) };
}

public abstract class PublisherBenchmarkBase
{
    private ServiceProvider _services = null!;

    protected IRabbitFlowPublisher Publisher { get; private set; } = null!;

    [GlobalSetup]
    public async Task SetupAsync()
    {
        await BenchBroker.DeclareQueueAsync();

        _services = BenchBroker.BuildServices();

        Publisher = _services.GetRequiredService<IRabbitFlowPublisher>();

        Prepare();

        // Opens the connection and puts a channel in the pool, so the measurement starts warm.
        Ensure((await Publisher.PublishAsync(BenchEvent.Create(16), BenchBroker.QueueName)).Success);
    }

    [GlobalCleanup]
    public async Task CleanupAsync() => await _services.DisposeAsync();

    protected virtual void Prepare()
    {
    }

    // A benchmark that silently measured failed publishes would report the cost of the error path.
    protected static void Ensure(bool success)
    {
        if (!success)
        {
            throw new InvalidOperationException("A publish failed during the benchmark.");
        }
    }
}

/// <summary>One message per call, awaited before the next one.</summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 10)]
public class SinglePublishBenchmarks : PublisherBenchmarkBase
{
    private BenchEvent _event = null!;

    private PublishOptions? _options;

    [Params(200, 4096)]
    public int PayloadBytes { get; set; }

    [Params(false, true)]
    public bool Mandatory { get; set; }

    protected override void Prepare()
    {
        _event = BenchEvent.Create(PayloadBytes);

        _options = Mandatory ? new PublishOptions { Mandatory = true } : null;
    }

    [Benchmark]
    public async Task Publish()
        => Ensure((await Publisher.PublishAsync(_event, BenchBroker.QueueName, options: _options)).Success);
}

/// <summary>1,000 single publishes issued by several publishers at once.</summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 10)]
public class ConcurrentPublishBenchmarks : PublisherBenchmarkBase
{
    private const int Messages = 1000;

    private BenchEvent _event = null!;

    [Params(16, 64)]
    public int Publishers { get; set; }

    protected override void Prepare() => _event = BenchEvent.Create(200);

    [Benchmark(OperationsPerInvoke = Messages)]
    public Task Publish()
        => Parallel.ForEachAsync(
            Enumerable.Range(0, Messages),
            new ParallelOptions { MaxDegreeOfParallelism = Publishers },
            async (_, ct) => Ensure((await Publisher.PublishAsync(_event, BenchBroker.QueueName, cancellationToken: ct)).Success));
}

/// <summary>One PublishBatchAsync call per operation: the reported time and allocation are per batch.</summary>
[MemoryDiagnoser]
[SimpleJob(warmupCount: 3, iterationCount: 10)]
public class BatchPublishBenchmarks : PublisherBenchmarkBase
{
    private BenchEvent[] _events = null!;

    private PublishOptions? _options;

    [Params(10, 100, 1000)]
    public int BatchSize { get; set; }

    [Params(ChannelMode.Transactional, ChannelMode.Confirm)]
    public ChannelMode Mode { get; set; }

    [Params(false, true)]
    public bool Mandatory { get; set; }

    protected override void Prepare()
    {
        _events = Enumerable.Range(0, BatchSize).Select(_ => BenchEvent.Create(200)).ToArray();

        _options = Mandatory ? new PublishOptions { Mandatory = true } : null;
    }

    [Benchmark]
    public async Task PublishBatch()
        => Ensure((await Publisher.PublishBatchAsync(_events, BenchBroker.QueueName, Mode, options: _options)).Success);
}
