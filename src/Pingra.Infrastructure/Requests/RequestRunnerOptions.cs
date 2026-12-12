using System.ComponentModel.DataAnnotations;
using Pingra.Application.Requests;
using Pingra.Domain.Monitors;
using Pingra.Domain.Requests;

namespace Pingra.Infrastructure.Requests;

/// <summary>Bound from "RequestRunner" (docs/request-runner.md). Every limit has a safe default; ranges keep a setting from opening it up.</summary>
public sealed class RequestRunnerOptions
{
    public const string SectionName = "RequestRunner";

    /// <summary>For the whole run: every redirect, the headers and reading the body.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:01:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>Until a connection is open. The guard gives each address of a name Checks:AddressConnectTimeout of it.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:00:30")]
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    [Range(0, 10)]
    public int MaxRedirects { get; set; } = 5;

    /// <summary>Of the request body, in UTF-8 bytes.</summary>
    [Range(0, 1024 * 1024)]
    public int MaxRequestBodyBytes { get; set; } = 256 * 1024;

    /// <summary>Of the response body after decompression. More is not read; the result is marked truncated.</summary>
    [Range(1024, 10 * 1024 * 1024)]
    public int MaxResponseBytes { get; set; } = 1024 * 1024;

    [Range(0, 100)]
    public int MaxRequestHeaders { get; set; } = 30;

    /// <summary>Names and values of all request headers together.</summary>
    [Range(256, 64 * 1024)]
    public int MaxRequestHeaderBytes { get; set; } = 16 * 1024;

    /// <summary>Response headers returned to the member; the rest is cut off (the size of all of them is limited to 32 KB).</summary>
    [Range(1, 500)]
    public int MaxResponseHeaders { get; set; } = 100;

    /// <summary>Including the query parameters. Never above the limit of monitors.</summary>
    [Range(64, MonitorUrl.MaxLength)]
    public int MaxUrlLength { get; set; } = MonitorUrl.MaxLength;

    [Range(0, 200)]
    public int MaxQueryParameters { get; set; } = 50;

    /// <summary>A larger request body is not kept in the history (only that there was one).</summary>
    [Range(0, 256 * 1024)]
    public int HistoryBodyBytes { get; set; } = 16 * 1024;

    /// <summary>Per member across all organizations, in addition to the limits of each organization's plan.</summary>
    [Range(1, 10_000)]
    public int UserRunsPerMinute { get; set; } = 30;

    [Range(1, 10_000)]
    public int UserRunsPerDay { get; set; } = 1000;

    public RequestRunnerLimits ToLimits() => new(
        new RequestLimits(MaxUrlLength, MaxRequestHeaders, MaxRequestHeaderBytes, MaxRequestBodyBytes), MaxQueryParameters, HistoryBodyBytes);
}
