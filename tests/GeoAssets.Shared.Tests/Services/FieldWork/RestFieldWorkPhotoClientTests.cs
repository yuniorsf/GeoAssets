using System.Net;
using System.Text;
using FluentAssertions;
using GeoAssets.Shared.Services.FieldWork;
using Xunit;

namespace GeoAssets.Shared.Tests.Services.FieldWork;

/// <summary>XD01-652: the photo routes over HTTP — the request's shape, and which failures are the server refusing the photo.</summary>
public sealed class RestFieldWorkPhotoClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }

        public byte[]? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            Body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return respond(request);
        }
    }

    private static RestFieldWorkPhotoClient Client(Handler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://fs.test/api/field-service/orders/") });

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Upload_PostsTheJpegToTheOrdersPhotos_WithItsStageAndItem()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.Created,
            """{"photoId":"6d1f8c2e-6b7e-4a1f-9a55-6f2b3c4d5e6f","serviceOrderId":"fw 1","duplicate":false,"rowVersion":"AQI="}"""));

        var outcome = await Client(handler).UploadAsync("fw 1", FieldWorkPhotoTarget.ForStage("Before", "US-EL-014"), [0xFF, 0xD8, 0xFF]);

        handler.Last!.Method.Should().Be(HttpMethod.Post);
        handler.Last.RequestUri!.AbsoluteUri.Should().Be("http://fs.test/api/field-service/orders/fw%201/photos?stage=Before&itemCode=US-EL-014");
        handler.Last.Content!.Headers.ContentType!.MediaType.Should().Be("image/jpeg");
        handler.Body.Should().Equal(0xFF, 0xD8, 0xFF);
        outcome.Should().BeEquivalentTo(new { Succeeded = true, Duplicate = false, RowVersion = new byte[] { 1, 2 } });
    }

    [Fact]
    public async Task Upload_OfAFtthSlotPhoto_NamesItsSlotOnly()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.Created,
            """{"photoId":"6d1f8c2e-6b7e-4a1f-9a55-6f2b3c4d5e6f","serviceOrderId":"ftth-1","duplicate":false,"rowVersion":"AQI="}"""));

        var outcome = await Client(handler).UploadAsync("ftth-1", FieldWorkPhotoTarget.ForSlot("PtoAndOnt"), [0xFF, 0xD8, 0xFF]);

        handler.Last!.RequestUri!.PathAndQuery.Should().Be("/api/field-service/orders/ftth-1/photos?slot=PtoAndOnt");
        outcome.Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task Upload_AnsweredAsADuplicate_Succeeds()
    {
        var handler = new Handler(_ => Json(HttpStatusCode.OK,
            """{"photoId":"6d1f8c2e-6b7e-4a1f-9a55-6f2b3c4d5e6f","serviceOrderId":"fw-1","duplicate":true,"rowVersion":"BQ=="}"""));

        var outcome = await Client(handler).UploadAsync("fw-1", FieldWorkPhotoTarget.ForStage("Before", "US-EL-014"), [0xFF, 0xD8, 0xFF]);

        outcome.Succeeded.Should().BeTrue();
        outcome.Duplicate.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, true)]
    [InlineData(HttpStatusCode.UnsupportedMediaType, true)]
    [InlineData(HttpStatusCode.UnprocessableEntity, true)]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task Upload_Failing_IsARefusalOnlyWhenTheServerRefusedThePhoto(HttpStatusCode status, bool refused)
    {
        var handler = new Handler(_ => Json(status, """{"title":"The photo is too large.","detail":"At most 5 MB."}"""));

        var outcome = await Client(handler).UploadAsync("fw-1", FieldWorkPhotoTarget.ForStage("Before", "US-EL-014"), [0xFF, 0xD8, 0xFF]);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refused.Should().Be(refused);
        outcome.RejectionReason.Should().Be("The photo is too large. At most 5 MB.");
    }

    [Fact]
    public async Task EvidenceKey_IsTheServersKey_OrNullWhenItHasNone()
    {
        var handler = new Handler(request => request.RequestUri!.AbsolutePath.Contains("fw-1", StringComparison.Ordinal)
            ? Json(HttpStatusCode.OK, """{"serviceOrderId":"fw-1","key":"k-1"}""")
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = Client(handler);

        (await client.GetEvidenceKeyAsync("fw-1")).Should().Be("k-1");
        handler.Last!.RequestUri!.AbsolutePath.Should().Be("/api/field-service/orders/fw-1/evidence-key");
        (await client.GetEvidenceKeyAsync("fw-2")).Should().BeNull();
    }
}
