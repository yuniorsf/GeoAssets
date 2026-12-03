using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace GeoAssets.Testing.Telemetry;

/// <summary>
/// Records the <c>traceparent</c> header of every request a host receives, ahead of the host's own pipeline — what the
/// previous hop's propagation actually put on the wire, independent of the spans either side exports.
/// </summary>
internal sealed class IncomingTraceparentRecorder(TelemetryCapture capture) : IStartupFilter
{
    public const string HeaderName = "traceparent";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, continuation) =>
        {
            var header = context.Request.Headers[HeaderName];
            capture.RecordIncoming(new IncomingTraceparent(context.Request.Path.Value ?? string.Empty, header.Count == 0 ? null : header.ToString()));
            return continuation(context);
        });
        next(app);
    };
}
