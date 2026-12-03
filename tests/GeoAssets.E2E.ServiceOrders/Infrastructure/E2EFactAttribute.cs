namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>A test against the running stack: skipped, with the reason, when no stack is configured (<see cref="E2ESettings"/>).</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class E2EFactAttribute : FactAttribute
{
    public E2EFactAttribute()
    {
        if (!E2ESettings.IsConfigured)
            Skip = E2ESettings.NotConfiguredReason;
    }
}
