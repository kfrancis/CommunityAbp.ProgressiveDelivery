using CommunityAbp.ProgressiveDelivery.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace CommunityAbp.ProgressiveDelivery.OpenTelemetry;

public static class ProgressiveDeliveryOpenTelemetryExtensions
{
    /// <summary>
    /// Registers the OpenTelemetry listener and the state gauges. Safe to call without ABP. Resolve
    /// <see cref="ProgressiveDeliveryStateMetrics"/> once at startup (the ABP module does this) so the state gauges
    /// are created before the first collection.
    /// </summary>
    public static IServiceCollection AddProgressiveDeliveryOpenTelemetry(
        this IServiceCollection services,
        Action<ProgressiveDeliveryOpenTelemetryOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<ProgressiveDeliveryOpenTelemetryOptions>();
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.TryAddSingleton<ProgressiveDeliveryStateMetrics>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProgressiveDeliveryTelemetry, OpenTelemetryProgressiveDeliveryTelemetry>());
        return services;
    }

    /// <summary>Subscribes the tracer provider to <see cref="ProgressiveDeliveryInstrumentation.ActivitySourceName"/>.</summary>
    public static TracerProviderBuilder AddProgressiveDeliveryInstrumentation(this TracerProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddSource(ProgressiveDeliveryInstrumentation.ActivitySourceName);
    }

    /// <summary>Subscribes the meter provider to <see cref="ProgressiveDeliveryInstrumentation.MeterName"/>.</summary>
    public static MeterProviderBuilder AddProgressiveDeliveryInstrumentation(this MeterProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddMeter(ProgressiveDeliveryInstrumentation.MeterName);
    }
}
