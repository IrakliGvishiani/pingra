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
        services.AddScoped<AuthService>();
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
