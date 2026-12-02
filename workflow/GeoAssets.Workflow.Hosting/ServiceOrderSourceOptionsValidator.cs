using GeoAssets.Core.Providers;
using Microsoft.Extensions.Options;

namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// Fails the host's startup on a <see cref="ServiceOrderSourceOptions"/> entry that is not a host name, has no owning
/// organization, or repeats another entry's tenant domain (ignoring case, as the gateway matches it).
/// </summary>
internal sealed class ServiceOrderSourceOptionsValidator : IValidateOptions<ServiceOrderSourceOptions>
{
    public ValidateOptionsResult Validate(string? name, ServiceOrderSourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < options.SiloSources.Count; i++)
        {
            var silo = options.SiloSources[i];
            var at = $"{ServiceOrderSourceOptions.SectionName}:SiloSources:{i}";

            if (!TenantDomain.IsValid(silo.TenantDomain))
                failures.Add($"{at}:TenantDomain '{silo.TenantDomain}' is not a host name.");
            else if (!seen.Add(silo.TenantDomain))
                failures.Add($"{at}:TenantDomain '{silo.TenantDomain}' is listed more than once.");

            if (silo.OrganizationId == Guid.Empty)
                failures.Add($"{at}:OrganizationId is required: the organization that owns the silo.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
