using System.Net;
using System.Text;
using System.Text.Json;

namespace OnboardingDemo.Tests;

internal sealed class StubHttpClientFactory(object responseObject) : IHttpClientFactory
{
    private readonly string _responseJson = JsonSerializer.Serialize(responseObject);

    public HttpClient CreateClient(string name) =>
        new(new StubHandler(_responseJson))
        {
            BaseAddress = new Uri("http://stub"),
        };

    private sealed class StubHandler(string responseJson) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json"),
            });
    }
}
