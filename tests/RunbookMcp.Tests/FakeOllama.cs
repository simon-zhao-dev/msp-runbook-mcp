using System.Net;
using System.Text.Json;

namespace RunbookMcp.Tests;

/// <summary>Stands in for Ollama's HTTP API: lists one model, and embeds each text as [length of the text, 1, 0, 0, ...].</summary>
public sealed class FakeOllama : HttpMessageHandler
{
    public string InstalledModel { get; init; } = "test-model:v1";
    public string Digest { get; init; } = "abc123";
    public int Dimensions { get; init; } = 2;
    public bool Stopped { get; set; }
    public bool Hangs { get; set; }
    public HttpStatusCode EmbedStatus { get; set; } = HttpStatusCode.OK;
    public int Requests { get; private set; }
    public List<string[]> EmbedRequests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests++;
        if (Stopped)
        {
            throw new HttpRequestException("Connection refused");
        }

        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (request.RequestUri!.AbsolutePath == "/api/tags")
        {
            return Json(new { models = new[] { new { name = InstalledModel, model = InstalledModel, digest = Digest } } });
        }

        Assert.Equal("/api/embed", request.RequestUri.AbsolutePath);
        var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
        Assert.Equal(InstalledModel, body.GetProperty("model").GetString());
        var texts = body.GetProperty("input").EnumerateArray().Select(t => t.GetString()!).ToArray();
        EmbedRequests.Add(texts);
        return EmbedStatus == HttpStatusCode.OK
            ? Json(new { model = InstalledModel, embeddings = texts.Select(Embed) })
            : new HttpResponseMessage(EmbedStatus) { Content = new StringContent("""{"error":"model crashed"}""") };
    }

    private float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        vector[0] = text.Length;
        vector[1] = 1;
        return vector;
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };
}
