using System.Net;
using Witnix.Core.Settings;

namespace Witnix.Core.Tests;

/// The token check reads Hugging Face's answers; here they come from a fake server.
public class HuggingFaceAccessTests
{
    sealed class FakeHuggingFace(HttpStatusCode whoami, HttpStatusCode file) : HttpMessageHandler
    {
        public readonly List<string> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {request.Headers.Authorization}");
            if (whoami == 0) throw new HttpRequestException("no network");
            var status = request.RequestUri.AbsolutePath.Contains("whoami") ? whoami : file;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    static async Task<(TokenCheck, FakeHuggingFace)> Check(string? token, HttpStatusCode whoami, HttpStatusCode file = HttpStatusCode.OK)
    {
        var fake = new FakeHuggingFace(whoami, file);
        using var http = new HttpClient(fake);
        return (await HuggingFaceAccess.CheckAsync(http, token, TestContext.Current.CancellationToken), fake);
    }

    [Fact]
    public async Task A_valid_token_with_the_terms_accepted_is_ok()
    {
        var (result, fake) = await Check(" hf_abc ", HttpStatusCode.OK);
        Assert.Equal(TokenCheck.Ok, result);
        Assert.Equal(["GET /api/whoami-v2 Bearer hf_abc", "HEAD /pyannote/speaker-diarization-community-1/resolve/main/plda/plda.npz Bearer hf_abc"], fake.Asked);
    }

    [Fact]
    public async Task Each_failure_says_what_to_fix()
    {
        Assert.Equal(TokenCheck.Missing, (await Check("  ", HttpStatusCode.OK)).Item1);
        Assert.Equal(TokenCheck.Invalid, (await Check("hf_x", HttpStatusCode.Unauthorized)).Item1);
        Assert.Equal(TokenCheck.TermsNotAccepted, (await Check("hf_x", HttpStatusCode.OK, HttpStatusCode.Forbidden)).Item1);
        Assert.Equal(TokenCheck.TermsNotAccepted, (await Check("hf_x", HttpStatusCode.OK, HttpStatusCode.Unauthorized)).Item1);
        Assert.Equal(TokenCheck.Offline, (await Check("hf_x", HttpStatusCode.ServiceUnavailable)).Item1);
        Assert.Equal(TokenCheck.Offline, (await Check("hf_x", 0)).Item1);
    }
}
