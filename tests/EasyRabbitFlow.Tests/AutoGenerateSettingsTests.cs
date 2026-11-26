using EasyRabbitFlow.Settings;
using EasyRabbitFlow.Tests.Helpers;

namespace EasyRabbitFlow.Tests;

public class AutoGenerateSettingsTests
{
    [Fact]
    public void GenerateExchange_IsOff_WhenNothingAsksForAnExchange()
    {
        Assert.False(new AutoGenerateSettings<TestConsumer>().GenerateExchange);
    }

    [Fact]
    public void GenerateExchange_IsOn_WhenAnExchangeNameIsSet()
    {
        Assert.True(new AutoGenerateSettings<TestConsumer> { ExchangeName = "orders" }.GenerateExchange);
    }

    [Fact]
    public void GenerateExchange_IsOn_WhenARoutingKeyIsSet()
    {
        Assert.True(new AutoGenerateSettings<TestConsumer> { RoutingKey = "created" }.GenerateExchange);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GenerateExchange_IgnoresBlankNames(string blank)
    {
        Assert.False(new AutoGenerateSettings<TestConsumer> { ExchangeName = blank, RoutingKey = blank }.GenerateExchange);
    }

    [Fact]
    public void GenerateExchange_SetToTrue_GeneratesWithTheDefaultNames()
    {
        var settings = new AutoGenerateSettings<TestConsumer> { GenerateExchange = true };

        Assert.True(settings.GenerateExchange);
        Assert.Null(settings.ExchangeName);
        Assert.Null(settings.RoutingKey);
    }

    [Fact]
    public void GenerateExchange_SetToFalse_WinsOverAConfiguredName_WhateverTheOrder()
    {
        var before = new AutoGenerateSettings<TestConsumer> { GenerateExchange = false };
        before.ExchangeName = "orders";

        var after = new AutoGenerateSettings<TestConsumer> { ExchangeName = "orders" };
        after.GenerateExchange = false;

        Assert.False(before.GenerateExchange);
        Assert.False(after.GenerateExchange);
    }
}
