using GeoAssets.Identity.Authentication;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>ServiceAuth's token provider for the tests: answers <see cref="Token"/>, or throws <see cref="Failure"/> when set.</summary>
internal sealed class MutableServiceCallerToken(string token) : IServiceAuthTokenProvider
{
    public string Token { get; set; } = token;

    public Exception? Failure { get; set; }

    public int Requests => _requests;

    private int _requests;

    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _requests);
        return Failure is { } failure ? Task.FromException<string>(failure) : Task.FromResult(Token);
    }
}
