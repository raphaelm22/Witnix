using System.Net;
using System.Net.Http.Headers;

namespace Witnix.Core.Settings;

/// What a Hugging Face token can do for speaker identification.
public enum TokenCheck
{
    /// Valid, and the pyannote terms are accepted: the models will download.
    Ok,
    /// No token given or saved.
    Missing,
    /// Hugging Face does not know the token (mistyped, revoked).
    Invalid,
    /// The token works, but its account has not accepted the model's terms yet.
    TermsNotAccepted,
    /// Hugging Face could not be reached: nothing was learned.
    Offline,
}

/// Asks Hugging Face whether a token can download the gated pyannote model, the way the
/// download itself will: who the token belongs to, then a file of the gated repo.
public static class HuggingFaceAccess
{
    public const string GatedRepo = "pyannote/speaker-diarization-community-1";
    public const string TermsUrl = "https://huggingface.co/" + GatedRepo;
    public const string TokensUrl = "https://huggingface.co/settings/tokens";
    public const string SignUpUrl = "https://huggingface.co/join";

    public static async Task<TokenCheck> CheckAsync(HttpClient http, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return TokenCheck.Missing;
        try
        {
            using (var who = await SendAsync(http, HttpMethod.Get, "https://huggingface.co/api/whoami-v2", token, ct))
            {
                if (who.StatusCode == HttpStatusCode.Unauthorized) return TokenCheck.Invalid;
                if (!who.IsSuccessStatusCode) return TokenCheck.Offline;
            }
            using var file = await SendAsync(http, HttpMethod.Head, $"https://huggingface.co/{GatedRepo}/resolve/main/plda/plda.npz", token, ct);
            return file.StatusCode switch
            {
                _ when file.IsSuccessStatusCode => TokenCheck.Ok,
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => TokenCheck.TermsNotAccepted,
                _ => TokenCheck.Offline,
            };
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return TokenCheck.Offline;
        }
    }

    static Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, string token, CancellationToken ct)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        return http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }
}
