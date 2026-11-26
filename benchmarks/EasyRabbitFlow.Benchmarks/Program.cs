using BenchmarkDotNet.Running;
using EasyRabbitFlow.Benchmarks;

// One broker for the whole run. BenchmarkDotNet executes every benchmark in a child process, which inherits the
// environment variables set here, so all of them publish to the same container.
await using var broker = await BenchBroker.StartAsync();

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
