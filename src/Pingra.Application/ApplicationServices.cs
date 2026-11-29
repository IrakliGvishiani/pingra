using Microsoft.Extensions.DependencyInjection;
using Pingra.Application.Auth;
using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Application.Organizations;

namespace Pingra.Application;

public static class ApplicationServices
{
    public static IServiceCollection AddPingraApplication(this IServiceCollection services)
    {
        services.AddScoped<RegisterAccount>();
        services.AddScoped<ConfirmEmail>();
        services.AddScoped<ResendConfirmation>();
        services.AddScoped<SignIn>();
        services.AddScoped<RefreshSession>();
        services.AddScoped<SignOut>();
        services.AddScoped<SignOutEverywhere>();
        services.AddScoped<RequestPasswordReset>();
        services.AddScoped<ResetPassword>();
        services.AddScoped<GetProfile>();
        services.AddScoped<SessionIssuer>();
        services.AddScoped<OneTimeTokenRedeemer>();
        services.AddScoped<OrganizationService>();
        services.AddScoped<PasswordRules>();
        services.AddScoped<ChangePassword>();
        services.AddScoped<UpdateProfile>();
        services.AddScoped<LeaveOrganization>();
        services.AddScoped<PreviewInvitation>();
        services.AddScoped<EmailJobHandler>();
        return services;
    }
}
