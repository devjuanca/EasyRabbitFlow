using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace EasyRabbitFlow.Benchmarks;

/// <summary>
/// The RabbitMQ broker the benchmarks publish to. Set RABBITFLOW_BENCH_HOST (and optionally _PORT, _USER, _PASSWORD)
/// to use an existing broker; otherwise a container is started from RABBITMQ_IMAGE (default rabbitmq:4.3-management,
/// the image the test suite uses).
/// </summary>
public sealed class BenchBroker : IAsyncDisposable
{
    public const string HostVariable = "RABBITFLOW_BENCH_HOST";
    public const string PortVariable = "RABBITFLOW_BENCH_PORT";
    public const string UserVariable = "RABBITFLOW_BENCH_USER";
    public const string PasswordVariable = "RABBITFLOW_BENCH_PASSWORD";

    /// <summary>
    /// Queue every benchmark publishes to. It keeps at most 1,000 messages and drops the oldest, so a long run
    /// measures the publish path rather than a broker that fills up.
    /// </summary>
    public const string QueueName = "bench-publish";

    private readonly RabbitMqContainer? _container;

    private BenchBroker(RabbitMqContainer? container) => _container = container;

    public static async Task<BenchBroker> StartAsync()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(HostVariable)))
        {
            return new BenchBroker(null);
        }

        var image = Environment.GetEnvironmentVariable("RABBITMQ_IMAGE");

        var container = new RabbitMqBuilder(string.IsNullOrWhiteSpace(image) ? "rabbitmq:4.3-management" : image)
            .WithUsername("guest")
            .WithPassword("guest")
            .Build();

        await container.StartAsync();

        Environment.SetEnvironmentVariable(HostVariable, container.Hostname);
        Environment.SetEnvironmentVariable(PortVariable, container.GetMappedPublicPort(5672).ToString());
        Environment.SetEnvironmentVariable(UserVariable, "guest");
        Environment.SetEnvironmentVariable(PasswordVariable, "guest");

        return new BenchBroker(container);
    }

    private static string Host => Environment.GetEnvironmentVariable(HostVariable)
        ?? throw new InvalidOperationException($"{HostVariable} is not set: run the benchmarks through Program.Main.");

    private static int Port => int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out var port) ? port : 5672;

    private static string User => Environment.GetEnvironmentVariable(UserVariable) ?? "guest";

    private static string Password => Environment.GetEnvironmentVariable(PasswordVariable) ?? "guest";

    /// <summary>
    /// Builds a container with EasyRabbitFlow pointed at the benchmark broker. Logging is registered without
    /// providers, as in an application that does not collect Debug logs.
    /// </summary>
    public static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));

        services.AddRabbitFlow(settings => settings.ConfigureHost(h =>
        {
            h.Host = Host;
            h.Port = Port;
            h.Username = User;
            h.Password = Password;
        }));

        return services.BuildServiceProvider();
    }

    public static async Task DeclareQueueAsync()
    {
        var factory = new ConnectionFactory { HostName = Host, Port = Port, UserName = User, Password = Password };

        await using var connection = await factory.CreateConnectionAsync("bench-setup");

        await using var channel = await connection.CreateChannelAsync();

        await channel.QueueDeclareAsync(BenchBroker.QueueName, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-max-length"] = 1000,
            ["x-overflow"] = "drop-head"
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_container != null)
        {
            await _container.DisposeAsync();
        }
    }
}
