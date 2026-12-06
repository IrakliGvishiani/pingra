using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pingra.Application.Auth;
using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Application.Checks;
using Pingra.Application.Monitors;
using Pingra.Application.Organizations;
using Pingra.Infrastructure.Email;
using Pingra.Infrastructure.Identity;
using Pingra.Infrastructure.Persistence;
using Pingra.Infrastructure.Security;

namespace Pingra.Infrastructure;

public static class AccountServices
{
    /// <summary>Accounts, sessions, organizations and monitors (API only).</summary>
    public static IServiceCollection AddPingraAccounts(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton(sp => new SessionLimits(
            TimeSpan.FromDays(sp.GetRequiredService<IOptions<AuthOptions>>().Value.RefreshAbsoluteLifetimeDays)));

        services.AddScoped<ILookupNormalizer, EmailLookupNormalizer>(); // before AddIdentityCore, which adds the default
        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequiredLength = 10;
                options.Password.RequireUppercase = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireDigit = true;
                options.Password.RequireNonAlphanumeric = true;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

                options.User.RequireUniqueEmail = true;
                options.User.AllowedUserNameCharacters = string.Empty; // the user name is the email address
                options.SignIn.RequireConfirmedEmail = true;
            })
            .AddEntityFrameworkStores<PingraDbContext>();

        services.AddScoped<CredentialCheck>();
        services.AddScoped<IAccountReader, UserAccounts>();
        services.AddScoped<IAccountRegistration, UserAccounts>();
        services.AddScoped<IAccountLock, UserAccounts>();
        services.AddScoped<IPasswordVerifier, UserAccounts>();
        services.AddScoped<IMailboxOwnerActions, UserAccounts>();
        services.AddScoped<IPasswordPolicy, IdentityPasswordPolicy>();
        services.AddScoped<IProfileWriter, ProfileWriter>();
        services.AddScoped<IPasswordChanger, PasswordChanger>();
        services.AddScoped<IInvitationPreviewReader, InvitationPreviewReader>();
        services.AddScoped<IRefreshTokenStore, RefreshTokenStore>();
        services.AddScoped<ISessionRevocation, RefreshTokenStore>();
        services.AddScoped<IOneTimeTokenStore, OneTimeTokenStore>();
        services.AddScoped<IOrganizations, OrganizationStore>();
        services.AddScoped<IOrganizationQueries, OrganizationStore>();
        services.AddScoped<IAuditLog, OrganizationStore>();
        services.AddScoped<IMembershipResolver, MemberStore>();
        services.AddScoped<IMemberQueries, MemberStore>();
        services.AddScoped<IInvitations, InvitationStore>();
        services.AddScoped<IInvitationQueries, InvitationStore>();
        services.AddScoped<IMonitors, MonitorStore>();
        services.AddScoped<IMonitorQueries, MonitorStore>();
        services.AddScoped<IPlans, MonitorStore>();
        services.AddScoped<ICheckResultQueries, CheckResultStore>();
        services.AddScoped<Application.StatusPages.IStatusPages, StatusPageStore>();
        services.AddScoped<Application.ApiKeys.IApiKeys, ApiKeyStore>();
        services.AddScoped<Application.ApiKeys.IApiKeyDirectory, ApiKeyDirectory>();
        services.AddScoped<Application.ApiKeys.IApiRequestLimit, ApiRequestLimit>();
        services.AddSingleton<Application.ApiKeys.IRandomBytes, Security.RandomBytes>();
        services.AddScoped<Application.StatusPages.IMonitorNames, MonitorNameStore>();
        services.AddScoped<Application.StatusPages.IPublicStatusReader, PublicStatusReader>();
        services.AddSingleton<Application.StatusPages.IPublicStatusCache, PublicStatusCache>();
        services.AddMemoryCache();
        services.AddOptions<PublicStatusOptions>().Bind(configuration.GetSection(PublicStatusOptions.Section)).Validate(o => o.CacheSeconds is >= 0 and <= 300, "PublicStatus settings are out of range.").ValidateOnStart();
        services.AddScoped<Application.Analytics.IChartSource, ChartStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddSingleton<ITokenGenerator, TokenGenerator>();
        services.AddSingleton<IAccessTokenIssuer, AccessTokenIssuer>();
        return services;
    }

    /// <summary>Email from account actions and invitations (API only).</summary>
    public static IServiceCollection AddPingraEmail(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddPingraEmailSending(configuration);
        services.AddSingleton(sp => new EmailTemplates(sp.GetRequiredService<IOptions<WebOptions>>().Value));
        services.AddSingleton<EmailQueue>();
        services.AddSingleton<IEmailQueue>(sp => sp.GetRequiredService<EmailQueue>());
        services.AddHostedService<EmailQueueService>();
        return services;
    }

    /// <summary>Only what is needed to send a message.</summary>
    public static IServiceCollection AddPingraEmailSending(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<WebOptions>()
            .Bind(configuration.GetSection(WebOptions.SectionName))
            .Validate(
                web => Uri.TryCreate(web.BaseUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https",
                "Web:BaseUrl must be an absolute http or https URL.")
            .ValidateOnStart();

        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        return services;
    }
}
