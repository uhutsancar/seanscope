using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Terminal.Hosting;

/// <summary>
/// What one API process does. The same binary can serve only HTTP, only the live SignalR hubs, only the background
/// jobs, or any mix of them (the default is all three), so price fan-out and order intake need not share a process.
/// </summary>
[Flags]
public enum ApiRoles
{
    None = 0,

    /// <summary>REST endpoints, the CSRF endpoint and client telemetry.</summary>
    Http = 1,

    /// <summary>The /hubs/* SignalR hubs and the Kafka fan-outs that feed them.</summary>
    Live = 2,

    /// <summary>Fill and alert engines, outbox relays and the periodic jobs.</summary>
    Background = 4,

    All = Http | Live | Background,
}

public sealed class ApiRoleOptions
{
    public const string Section = "Api";
    public const string Default = "http,live,background";

    /// <summary>Comma-separated: http, live, background.</summary>
    [ApiRoleList]
    public string Roles { get; init; } = Default;
}

public static class ApiRoleSetup
{
    private static readonly Dictionary<string, ApiRoles> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["http"] = ApiRoles.Http,
        ["live"] = ApiRoles.Live,
        ["background"] = ApiRoles.Background,
    };

    /// <summary>
    /// Registers the role setting (an unknown name fails at start) and returns the roles to register services for.
    /// Admin commands never start the host, so they run whatever the roles say.
    /// </summary>
    public static ApiRoles AddApiRoles(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ApiRoleOptions>()
            .BindConfiguration(ApiRoleOptions.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        return Parse(configuration[$"{ApiRoleOptions.Section}:{nameof(ApiRoleOptions.Roles)}"]).Roles;
    }

    /// <summary>An empty setting means every role; names are trimmed and compared case-insensitively.</summary>
    public static (ApiRoles Roles, IReadOnlyList<string> Unknown) Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (ApiRoles.All, []);
        }

        var roles = ApiRoles.None;
        var unknown = new List<string>();
        foreach (var name in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Names.TryGetValue(name, out var role))
            {
                roles |= role;
            }
            else
            {
                unknown.Add(name);
            }
        }

        return (roles, unknown);
    }
}

[AttributeUsage(AttributeTargets.Property)]
internal sealed class ApiRoleListAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        var (roles, unknown) = ApiRoleSetup.Parse(value as string);
        if (unknown.Count > 0)
        {
            return new ValidationResult($"Unknown API role(s): {string.Join(", ", unknown)}. Use http, live or background.");
        }

        return roles == ApiRoles.None ? new ValidationResult("At least one API role is required.") : ValidationResult.Success;
    }
}
