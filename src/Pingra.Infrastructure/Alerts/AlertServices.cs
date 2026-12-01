using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pingra.Application.Alerts;
using Pingra.Application.Email;
using Pingra.Domain.Alerts;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Alerts;

/// <summary>Bound from "Alerts".</summary>
public sealed class AlertOptions
{
    public const string SectionName = "Alerts";

    /// <summary>For a webhook from the start to the headers of the answer. Has to be shorter than Alerts:SendTimeout.</summary>
    [Range(typeof(TimeSpan), "00:00:00.100", "00:01:00")]
    public TimeSpan WebhookTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Replaces the default schedule. Not set by default, because the binder would add to a list that is.</summary>
    public TimeSpan[]? RetryDelays { get; set; }
}

public static class AlertServices
{
    /// <summary>
    /// Sending what is in the outbox (Worker only). Needs AddPingraPersistence, AddPingraSecrets, AddPingraChecks,
    /// AddPingraCheckStores and AddPingraAlertStores.
    /// </summary>
    public static IServiceCollection AddPingraAlertSending(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AlertOptions>()
            .Bind(configuration.GetSection(AlertOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => options.RetryDelays is null || options.RetryDelays.All(d => d > TimeSpan.Zero && d <= TimeSpan.FromDays(7)),
                "Alerts:RetryDelays must be positive and at most 7 days.")
            .ValidateOnStart();
        services.AddPingraEmailSending(configuration);
        services.AddSingleton(sp =>
            sp.GetRequiredService<IOptions<AlertOptions>>().Value.RetryDelays is { } delays ? new RetrySchedule(delays) : RetrySchedule.Default);
        services.AddSingleton(sp => new AlertEmail(sp.GetRequiredService<IOptions<WebOptions>>().Value));

        // One sender for each type of channel.
        services.AddScoped<IAlertSender, EmailAlertSender>();
        services.AddSingleton<IAlertSender, WebhookAlertSender>();
        services.AddScoped<AlertSenders>();

        services.AddScoped<IDeliveryLeases, DeliveryLeaseStore>();
        services.AddScoped<IDeliveryLock, DeliveryLeaseStore>();
        services.AddScoped<IDeliveries, DeliveryStore>();
        services.AddScoped<RecipientFinder>();
        services.AddScoped<SendAlert>();
        services.AddScoped<CompleteDelivery>();
        return services;
    }
}
