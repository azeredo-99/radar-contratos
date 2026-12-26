using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Radar.Search;

public sealed class ElasticsearchException(string message) : Exception(message);

/// <summary>
/// The few Elasticsearch calls the project needs, as plain JSON over HTTP (ADR-0006).
/// The request bodies are the same JSON as in the Elasticsearch documentation.
/// </summary>
public sealed class ElasticsearchClient(HttpClient http)
{
    public async Task<JsonNode> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new ElasticsearchException($"{method} {path} returned {(int)response.StatusCode}: {Truncate(text)}");
        }

        return JsonNode.Parse(text) ?? new JsonObject();
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        using var response = await http.SendAsync(request, cancellationToken);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => true,
            HttpStatusCode.NotFound => false,
            var status => throw new ElasticsearchException($"HEAD {path} returned {(int)status}"),
        };
    }

    /// <summary>Sends one _bulk request and fails if any item failed.</summary>
    public async Task BulkAsync(string index, string ndjson, CancellationToken cancellationToken)
    {
        using var content = new StringContent(ndjson, Encoding.UTF8, "application/x-ndjson");
        using var response = await http.PostAsync($"/{index}/_bulk", content, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new ElasticsearchException($"_bulk returned {(int)response.StatusCode}: {Truncate(result.GetRawText())}");
        }

        if (!result.GetProperty("errors").GetBoolean())
        {
            return;
        }

        foreach (var item in result.GetProperty("items").EnumerateArray())
        {
            var action = item.EnumerateObject().First().Value;
            var status = action.GetProperty("status").GetInt32();
            if (status >= 300 && status != 404) // deleting a document that is not there is fine
            {
                throw new ElasticsearchException($"_bulk item failed with {status}: {Truncate(action.GetRawText())}");
            }
        }
    }

    private static string Truncate(string text) => text.Length <= 500 ? text : text[..500] + "…";
}
