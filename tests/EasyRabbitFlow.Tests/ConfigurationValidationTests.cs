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
            cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web, o => o.WriteIndented = true);
            cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web, o => o.WriteIndented = false);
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
            cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web, o => o.WriteIndented = true);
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
#pragma warning disable CS0618 // The delegate-only form is deprecated but still supported.
        Assert.Throws<ArgumentNullException>(() => configurator.ConfigureJsonSerializerOptions((Action<System.Text.Json.JsonSerializerOptions>)null!));
#pragma warning restore CS0618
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

    private static System.Text.Json.JsonSerializerOptions RegisteredJsonOptions(ServiceCollection services)
    {
        using var sp = services.BuildServiceProvider();

        return sp.GetRequiredKeyedService<System.Text.Json.JsonSerializerOptions>("RabbitFlowJsonSerializer");
    }

    [Fact]
    public void ConfigureJsonSerializerOptions_FromWebDefaults_KeepsWhatTheDelegateDoesNotTouch()
    {
        var services = new ServiceCollection();

        services.AddRabbitFlow(cfg => cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web, o =>
            o.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull));

        var options = RegisteredJsonOptions(services);

        Assert.Equal(System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull, options.DefaultIgnoreCondition);
        Assert.Same(System.Text.Json.JsonNamingPolicy.CamelCase, options.PropertyNamingPolicy);
        Assert.True(options.PropertyNameCaseInsensitive);
        Assert.Equal(System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString, options.NumberHandling);
    }

    [Fact]
    public void ConfigureJsonSerializerOptions_FromGeneralDefaults_IsPlainSystemTextJson()
    {
        var services = new ServiceCollection();

        services.AddRabbitFlow(cfg => cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.General, o => o.WriteIndented = true));

        var options = RegisteredJsonOptions(services);

        Assert.True(options.WriteIndented);
        Assert.Null(options.PropertyNamingPolicy);
        Assert.False(options.PropertyNameCaseInsensitive);
    }

    [Fact]
    public void ConfigureJsonSerializerOptions_ObsoleteDelegate_StillStartsFromEmptyOptions()
    {
        // Unchanged on purpose: applications that rely on it keep the exact format of their messages.
        var services = new ServiceCollection();

#pragma warning disable CS0618 // The delegate-only form is deprecated but still supported.
        services.AddRabbitFlow(cfg => cfg.ConfigureJsonSerializerOptions(o => o.PropertyNameCaseInsensitive = true));
#pragma warning restore CS0618

        var options = RegisteredJsonOptions(services);

        Assert.True(options.PropertyNameCaseInsensitive);
        Assert.Null(options.PropertyNamingPolicy);
        Assert.Equal(System.Text.Json.Serialization.JsonNumberHandling.Strict, options.NumberHandling);
    }

    [Fact]
    public void ConfigureJsonSerializerOptions_Instance_IsUsedExactlyAsGiven()
    {
        var services = new ServiceCollection();

        services.AddRabbitFlow(cfg => cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerOptions.Default));

        var options = RegisteredJsonOptions(services);

        Assert.Same(System.Text.Json.JsonSerializerOptions.Default, options);
        Assert.Null(options.PropertyNamingPolicy);
        Assert.False(options.PropertyNameCaseInsensitive);
    }

    [Fact]
    public void ConfigureJsonSerializerOptions_EveryForm_CountsAsTheSameSetting()
    {
        var ex = Assert.Throws<RabbitFlowException>(() => new ServiceCollection().AddRabbitFlow(cfg =>
        {
            cfg.ConfigureJsonSerializerOptions(new System.Text.Json.JsonSerializerOptions());
            cfg.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web, o => o.WriteIndented = true);
        }));

        Assert.Contains("ConfigureJsonSerializerOptions", ex.Message);

        var configurator = new RabbitFlowConfigurator(new ServiceCollection());

        Assert.Throws<ArgumentNullException>(() => configurator.ConfigureJsonSerializerOptions((System.Text.Json.JsonSerializerOptions)null!));
        Assert.Throws<ArgumentNullException>(() => configurator.ConfigureJsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web, null!));
    }

    [Fact]
    public void WithoutConfigureJsonSerializerOptions_TheDefaultIsTheWebOptions()
    {
        Assert.Same(System.Text.Json.JsonSerializerOptions.Web, EasyRabbitFlow.Settings.RabbitFlowJson.Default);
    }
}
