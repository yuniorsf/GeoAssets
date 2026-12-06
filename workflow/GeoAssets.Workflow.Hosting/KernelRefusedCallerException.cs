namespace GeoAssets.Workflow.Hosting;

/// <summary>
/// The kernel answered 403 to one of its caller-scoped identity routes (<c>me</c>, <c>policies</c>) for the caller's own
/// forwarded token (XD01-583): an access decision about the caller — e.g. <c>403 organization.mismatch</c>, a token naming
/// another organization than the caller's identity record (XD01-491/492) — not this host's dependency being unavailable.
/// <see cref="KernelFailureTranslation"/> answers it 403 with the kernel's problem code (<see cref="KernelProblemCode"/>),
/// else <see cref="KernelFailureTranslation.ForbiddenProblemCode"/>. Carries the kernel's problem <c>code</c>, <c>title</c> and
/// <c>detail</c> as the kernel wrote them, and the kernel route — never the token.
/// </summary>
public sealed class KernelRefusedCallerException : Exception
{
    public KernelRefusedCallerException()
        : this("The GeoAssets kernel refused the caller.")
    {
    }

    public KernelRefusedCallerException(string message)
        : base(message)
    {
    }

    public KernelRefusedCallerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public KernelRefusedCallerException(string? kernelPath, string? kernelProblemCode, string? kernelTitle, string? kernelDetail)
        : base($"The GeoAssets kernel answered 403 to {kernelPath ?? "(unknown route)"} for the caller's forwarded token " +
            $"(problem code '{kernelProblemCode ?? "(none)"}').")
    {
        KernelPath = kernelPath;
        KernelProblemCode = kernelProblemCode;
        KernelTitle = kernelTitle;
        KernelDetail = kernelDetail;
    }

    /// <summary>The kernel route that answered 403 (its path, e.g. <c>/api/identity/me</c>).</summary>
    public string? KernelPath { get; }

    /// <summary>The <c>code</c> of the kernel's problem body (e.g. <c>organization.mismatch</c>), when it carried one.</summary>
    public string? KernelProblemCode { get; }

    /// <summary>The <c>title</c> of the kernel's problem body, when it carried one.</summary>
    public string? KernelTitle { get; }

    /// <summary>The <c>detail</c> of the kernel's problem body, when it carried one.</summary>
    public string? KernelDetail { get; }
}
