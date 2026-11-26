using EasyRabbitFlow.Exceptions;
using EasyRabbitFlow.Services;
using EasyRabbitFlow.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RabbitMQ.Client;
using System;

namespace EasyRabbitFlow
{
    public static class DependencyInjection
    {
        /// <summary>
        /// Configures core RabbitFlow services using the provided configurator.
        /// </summary>
        /// <param name="services">The <see cref="IServiceCollection"/> where RabbitFlow dependencies are registered.</param>
        /// <param name="configurator">
        /// An optional delegate for customizing RabbitFlow configuration, such as connection settings or feature enablement.
        /// </param>
        /// <returns>The same <see cref="IServiceCollection"/> instance for fluent chaining.</returns>
        /// <remarks>
        /// Call this method to register the essential RabbitFlow components such as:
        /// <list type="bullet">
        ///   <item><description><see cref="IRabbitFlowPublisher"/> for publishing messages.</description></item>
        ///   <item><description><see cref="IRabbitFlowTemporary"/> for temporary queue handling.</description></item>
        ///   <item><description><see cref="IRabbitFlowPurger"/> for queue purging.</description></item>
        ///   <item><description><see cref="IRabbitFlowState"/> for internal flow management.</description></item>
        ///   <item><description><see cref="IRabbitFlowConsumerMonitor"/> for reading the runtime state of the registered consumers.</description></item>
        /// </list>
        /// Use this when you need RabbitFlow features like publishing or purging without consumer auto-registration.
        /// </remarks>
        public static IServiceCollection AddRabbitFlow(this IServiceCollection services, Action<RabbitFlowConfigurator> configurator = default!)
        {
            configurator ??= _ => { };

            var settings = new RabbitFlowConfigurator(services);

            configurator.Invoke(settings);

            // Stands in until ConfigureHost (or the application itself) registers the real one, so a missing host
            // configuration says what to do instead of failing as an unresolved dependency.
            services.TryAddSingleton<ConnectionFactory>(_ => throw new RabbitFlowException(
                "[RABBIT-FLOW]: No RabbitMQ host is configured. Call ConfigureHost(...) inside AddRabbitFlow(cfg => ...), " +
                "or register your own ConnectionFactory."));

            services.AddSingleton<IRabbitFlowPublisher, RabbitFlowPublisher>();

            services.AddSingleton<IRabbitFlowState, RabbitFlowState>();

            services.AddSingleton<IRabbitFlowTemporary, RabbitFlowTemporary>();

            services.AddSingleton<IRabbitFlowPurger, RabbitFlowPurger>();

            // One monitor per container: the consumer host fills it and IRabbitFlowConsumerMonitor reads it.
            services.TryAddSingleton<RabbitFlowConsumerMonitor>();

            services.TryAddSingleton<IRabbitFlowConsumerMonitor>(sp => sp.GetRequiredService<RabbitFlowConsumerMonitor>());

            return services;
        }

        /// <summary>
        /// Registers the <see cref="ConsumerHostedService"/> in the dependency injection container.
        /// </summary>
        /// <param name="services">The <see cref="IServiceCollection"/> used to configure dependency injection.</param>
        /// <returns>The same <see cref="IServiceCollection"/> instance for fluent chaining.</returns>
        /// <remarks>
        /// This service automatically discovers and initializes all consumers registered via 
        /// <see cref="ConsumerSettings{T}"/> when the application starts.
        /// <para>
        /// Use this method only when your application is responsible for consuming messages from RabbitMQ.
        /// For publishing-only scenarios, you can omit this registration.
        /// </para>
        /// </remarks>
        public static IServiceCollection UseRabbitFlowConsumers(this IServiceCollection services)
        {
            services.AddHostedService<ConsumerHostedService>();

            services.AddHostedService<DeadLetterReprocessorHostedService>();

            return services;
        }
    }
}