using System.Globalization;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Providers;

namespace GeoAssets.Shared.Services;

/// <summary>
/// The localization keys of the provider connect form's remote-file messages (XD01-588): why a typed URL is refused
/// (<see cref="AddressProblemKey"/>) and why reading the file it names failed (<see cref="ConnectError"/>, by Core's
/// <see cref="IRemoteFileFailure.FailureCode"/>). Kept out of the components so every branch is testable.
/// </summary>
public static class ProviderConnectMessages
{
    /// <summary>The prefix of a remote-file failure's message key; the rest is its <see cref="IRemoteFileFailure.FailureCode"/>.</summary>
    public const string RemoteFileFailurePrefix = "pool.remoteFile.";

    /// <summary>The placeholder of a URL input.</summary>
    public const string UrlPlaceholderKey = "pool.remoteUrl.placeholder";

    /// <summary>The message key of why a typed URL is refused; <see langword="null"/> for <see cref="RemoteFileUrlProblem.None"/>.</summary>
    public static string? AddressProblemKey(RemoteFileUrlProblem problem) => problem switch
    {
        RemoteFileUrlProblem.None => null,
        RemoteFileUrlProblem.NotAUrl => "pool.remoteUrl.notAUrl",
        RemoteFileUrlProblem.Credentials => "pool.remoteUrl.credentials",
        _ => "pool.remoteUrl.notSecure",
    };

    /// <summary>
    /// What a failed connect shows: the localized message of the first <see cref="IRemoteFileFailure"/> in
    /// <paramref name="exception"/>'s chain (a plugin wraps it), its <c>{0}</c> the server's status; otherwise — or when
    /// <paramref name="localizer"/> has no translation for its code — the exception's own message.
    /// </summary>
    public static string ConnectError(Exception exception, IJsonStringLocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(localizer);

        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is not IRemoteFileFailure failure)
                continue;

            var key = RemoteFileFailurePrefix + failure.FailureCode;
            if (string.Equals(localizer[key], key, StringComparison.Ordinal))
                break;

            var status = failure.StatusCode is { } code ? ((int)code).ToString(CultureInfo.InvariantCulture) : "?";
            return localizer.GetString(key, status);
        }

        return exception.Message;
    }
}
