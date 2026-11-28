using Pingra.Application.Common;
using Pingra.Application.Email;
using Pingra.Domain.Common;
using Pingra.Domain.Organizations;

namespace Pingra.Application.Tests;

public sealed class EmailTests
{
    private readonly EmailTemplates _templates = new(new WebOptions { BaseUrl = "https://pingra.example/app/" });

    [Fact]
    public void Links_use_the_configured_base_url_and_keep_the_token_in_the_fragment()
    {
        Assert.Contains(
            "https://pingra.example/app/auth/confirm-email#token=abc", _templates.Confirm("a@b.cd", "A", "abc").TextBody, StringComparison.Ordinal);
        Assert.Contains(
            "https://pingra.example/app/auth/reset-password#token=abc", _templates.ResetPassword("a@b.cd", "A", "abc").TextBody, StringComparison.Ordinal);
        Assert.Contains(
            "https://pingra.example/app/invitations/accept#token=abc", _templates.Invite("a@b.cd", "Org", "Admin", "abc").TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void User_supplied_text_is_encoded_in_html()
    {
        var mail = _templates.Confirm("a@b.cd", "<script>alert(1)</script>", "abc");
        Assert.DoesNotContain("<script>", mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", mail.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Subjects_contain_no_user_supplied_text() =>
        Assert.DoesNotContain("Evil", _templates.Invite("a@b.cd", "Evil", "Admin", "abc").Subject, StringComparison.Ordinal);

    [Fact]
    public void An_invitation_job_does_not_print_its_token() =>
        Assert.DoesNotContain("abc123", new EmailJob.Invitation("a@b.cd", "Org", "Admin", "abc123").ToString(), StringComparison.Ordinal);
}

public sealed class CommonTests
{
    [Fact]
    public void A_scope_enters_one_tenant_only()
    {
        var tenant = new CurrentTenant();
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => tenant.Enter(Guid.Empty, OrganizationRole.Owner));
        Assert.Null(tenant.OrganizationId);

        tenant.Enter(id, OrganizationRole.Viewer);
        tenant.Enter(id, OrganizationRole.Owner);

        Assert.Equal((id, OrganizationRole.Owner), (tenant.OrganizationId, tenant.Role));
        Assert.Throws<InvalidOperationException>(() => tenant.Enter(Guid.NewGuid(), OrganizationRole.Owner));
        Assert.Equal(id, tenant.OrganizationId);
    }

    [Theory]
    [InlineData(null, null, 0, 20)]
    [InlineData(3, 10, 20, 10)]
    [InlineData(1_000_000, 100, 99_999_900, 100)]
    public void Page_requests(int? page, int? size, int skip, int take)
    {
        var request = PageRequest.Create(page, size);
        Assert.Equal((skip, take), (request.Skip, request.PageSize));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1_000_001, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public void Page_requests_out_of_range(int page, int size) =>
        Assert.Equal(ErrorCodes.OutOfRange, Assert.Single(Assert.Throws<DomainException>(() => PageRequest.Create(page, size)).Errors).Code);
}
