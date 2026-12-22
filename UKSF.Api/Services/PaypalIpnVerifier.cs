using System.Net.Http.Headers;
using System.Text;

namespace UKSF.Api.Services;

public enum PaypalIpnVerification
{
    Unavailable,
    Verified,
    Invalid
}

public interface IPaypalIpnVerifier
{
    Task<PaypalIpnVerification> Verify(string rawBody, bool sandbox);
}

public class PaypalIpnVerifier : IPaypalIpnVerifier
{
    public const string LiveUrl = "https://ipnpb.paypal.com/cgi-bin/webscr";
    public const string SandboxUrl = "https://ipnpb.sandbox.paypal.com/cgi-bin/webscr";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly HttpClient _client;

    public PaypalIpnVerifier(HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        switch (handler)
        {
            case SocketsHttpHandler sockets: sockets.AllowAutoRedirect = false; break;
            case HttpClientHandler http:     http.AllowAutoRedirect = false; break;
        }

        _client = new HttpClient(handler, disposeHandler: false) { Timeout = timeout ?? DefaultTimeout };
    }

    public async Task<PaypalIpnVerification> Verify(string rawBody, bool sandbox)
    {
        var payload = Encoding.Latin1.GetBytes("cmd=_notify-validate&" + rawBody);
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded");
        using var request = new HttpRequestMessage(HttpMethod.Post, sandbox ? SandboxUrl : LiveUrl) { Content = content };
        request.Headers.TryAddWithoutValidation("User-Agent", "UKSF-IPN");

        using var response = await _client.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            return PaypalIpnVerification.Unavailable;
        }

        var text = (await response.Content.ReadAsStringAsync()).Trim();
        return text switch
        {
            "VERIFIED" => PaypalIpnVerification.Verified,
            "INVALID"  => PaypalIpnVerification.Invalid,
            _          => PaypalIpnVerification.Unavailable
        };
    }
}
