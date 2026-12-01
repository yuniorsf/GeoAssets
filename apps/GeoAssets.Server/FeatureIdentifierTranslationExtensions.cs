using GeoAssets.Core.Services;

namespace GeoAssets.Server;

/// <summary>
/// Answers a feature write whose <c>id</c> is blank or longer than <see cref="GeoFeatureIdentifiers.MaxLength"/>, or whose
/// <c>assetTypeId</c> is longer (<see cref="GeoFeatureIdentifierException"/>, XD01-498), with <c>400</c> and the problem
/// code <see cref="ProblemCode"/> instead of an unhandled 500 — on every route that writes through the store: the
/// single-feature writes (kernel and silo), <c>features/bulk</c>, <c>features/load</c> and <c>mutation-batches</c>. The
/// store refuses the feature before anything is written. The problem carries the offending <c>field</c> and the
/// <c>maxLength</c>, never the value.
/// </summary>
public static partial class FeatureIdentifierTranslationExtensions
{
    public const string ProblemCode = "feature.invalid-id";

    /// <summary>Wraps the rest of the pipeline; place before the endpoints that write features.</summary>
    public static IApplicationBuilder UseFeatureIdentifierTranslation(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(async (context, next) =>
        {
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (GeoFeatureIdentifierException ex) when (!context.Response.HasStarted)
            {
                var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FeatureIdentifierTranslationExtensions));
                if (logger.IsEnabled(LogLevel.Information))
                    LogRefused(logger, context.Request.Path, ex.Field, ex.Length);

                await Results.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Invalid feature identifier",
                        detail: ex.Message,
                        extensions: new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["code"] = ProblemCode,
                            ["field"] = ex.Field,
                            ["maxLength"] = GeoFeatureIdentifiers.MaxLength,
                        })
                    .ExecuteAsync(context).ConfigureAwait(false);
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Path}: feature write refused, its {Field} has {Length} characters")]
    private static partial void LogRefused(ILogger logger, PathString path, string field, int length);
}
