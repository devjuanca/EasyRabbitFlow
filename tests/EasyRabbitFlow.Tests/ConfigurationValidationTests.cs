using EasyRabbitFlow.Exceptions;
using EasyRabbitFlow.Services;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace EasyRabbitFlow.Tests;

public class ConfigurationValidationTests
{
    [Fact]
    public void ConfigureHost_CalledTwice_IsRejected()
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<RabbitFlowException>(() => services.AddRabbitFlow(cfg =>
        {
            cfg.ConfigureHost(h => h.Host = "first");
            cfg.ConfigureHost(h => h.Host = "second");
        }));

        Assert.Contains("ConfigureHost", ex.Message);
    }

    [Fact]
    public void ConfigureJsonSerializerOptions_CalledTwice_IsRejected()
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<RabbitFlowException>(() => services.AddRabbitFlow(cfg =>
        {
            cfg.ConfigureJsonSerializerOptions(o => o.WriteIndented = true);
            cfg.ConfigureJsonSerializerOptions(o => o.WriteIndented = false);
        }));

        Assert.Contains("ConfigureJsonSerializerOptions", ex.Message);
    }

    [Fact]
    public void ConfigurePublisher_CalledTwice_IsRejected()
    {
        var services = new ServiceCollection();

        var ex = Assert.Throws<RabbitFlowException>(() => services.AddRabbitFlow(cfg =>
        {
            cfg.ConfigurePublisher(p => p.MaxPooledChannels = 4);
            cfg.ConfigurePublisher(p => p.MaxPooledChannels = 16);
        }));

        Assert.Contains("ConfigurePublisher", ex.Message);
    }

    [Fact]
    public void ConfigureHost_InASecondAddRabbitFlowCall_IsRejected()
    {
        var services = new ServiceCollection();

        services.AddRabbitFlow(cfg => cfg.ConfigureHost(h => h.Host = "first"));

        var ex = Assert.Throws<RabbitFlowException>(() => services.AddRabbitFlow(cfg => cfg.ConfigureHost(h => h.Host = "second")));

        Assert.Contains("ConfigureHost", ex.Message);
    }

    [Fact]
    public void EachConfigureMethod_CalledOnce_IsAccepted()
    {
        var services = new ServiceCollection();

        services.AddRabbitFlow(cfg =>
        {
            cfg.ConfigureHost(h => h.Host = "broker");
            cfg.ConfigureJsonSerializerOptions(o => o.WriteIndented = true);
            cfg.ConfigurePublisher(p => p.MaxPooledChannels = 4);
        });

        using var sp = services.BuildServiceProvider();

        Assert.Equal("broker", sp.GetRequiredService<ConnectionFactory>().HostName);
    }

    [Fact]
    public void NullConfigurationDelegates_AreRejected()
    {
        var configurator = new RabbitFlowConfigurator(new ServiceCollection());

        Assert.Throws<ArgumentNullException>(() => configurator.ConfigureHost(null!));
        Assert.Throws<ArgumentNullException>(() => configurator.ConfigureJsonSerializerOptions(null!));
    }

    [Fact]
    public void WithoutConfigureHost_UsingTheLibrary_FailsNamingTheMissingCall()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRabbitFlow();

        using var sp = services.BuildServiceProvider();

        var ex = Assert.Throws<RabbitFlowException>(() => sp.GetRequiredService<IRabbitFlowPublisher>());

        Assert.Contains("ConfigureHost", ex.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WithoutConfigureHost_AConnectionFactoryRegisteredByTheApplication_IsUsed(bool registeredBeforeAddRabbitFlow)
    {
        var own = new ConnectionFactory { HostName = "own-broker" };

        var services = new ServiceCollection();
        services.AddLogging();

        if (registeredBeforeAddRabbitFlow)
        {
            services.AddSingleton(own);
        }

        services.AddRabbitFlow();

        if (!registeredBeforeAddRabbitFlow)
        {
            services.AddSingleton(own);
        }

        using var sp = services.BuildServiceProvider();

        Assert.Same(own, sp.GetRequiredService<ConnectionFactory>());
        Assert.NotNull(sp.GetRequiredService<IRabbitFlowPublisher>());
    }
}
