namespace Pingra.Application.Requests;

// Everything is nullable on purpose: missing values become field errors instead of a parse failure. None of these types prints its
// values, because URLs, headers, bodies and credentials are whatever the member typed.

public sealed record NameValueInput(string? Name = null, string? Value = null, bool? IsSecret = null)
{
    public override string ToString() => nameof(NameValueInput);
}

/// <summary>Type: none, json, text or form. Json and text use <see cref="Content"/>, form uses <see cref="Form"/>.</summary>
public sealed record RunBodyInput(string? Type = null, string? Content = null, IReadOnlyList<NameValueInput?>? Form = null)
{
    public override string ToString() => nameof(RunBodyInput);
}

/// <summary>Type: none, bearer (Token) or basic (Username, Password). Becomes a secret Authorization header.</summary>
public sealed record RunAuthInput(string? Type = null, string? Token = null, string? Username = null, string? Password = null)
{
    public override string ToString() => nameof(RunAuthInput);
}

public sealed record RunRequestInput(
    string? Method = null,
    string? Url = null,
    IReadOnlyList<NameValueInput?>? Headers = null,
    IReadOnlyList<NameValueInput?>? Query = null,
    RunBodyInput? Body = null,
    RunAuthInput? Auth = null)
{
    public override string ToString() => nameof(RunRequestInput);
}

/// <summary>Either a request of the history or a request definition, and what the monitor needs in addition.</summary>
public sealed record CreateMonitorFromRequestInput(
    Guid? HistoryId = null, RunRequestInput? Request = null, string? Name = null, int? IntervalSeconds = null)
{
    public override string ToString() => nameof(CreateMonitorFromRequestInput);
}
