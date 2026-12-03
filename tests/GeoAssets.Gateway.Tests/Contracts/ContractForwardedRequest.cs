namespace GeoAssets.Gateway.Tests.Contracts;

/// <summary>XD01-528: a request as a <see cref="ContractBackend"/> received it from the gateway.</summary>
internal sealed record ContractForwardedRequest(
    string Backend, string Method, string Path, string Query, IReadOnlyDictionary<string, string> Headers, string Body);
