using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TravelPlanner.Models;

namespace TravelPlanner.Services
{
    public class OpenAIServices
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly HttpClient _http = new();
        private readonly string _endpoint;
        private readonly string _apiKey;
        private readonly string _deploymentName;
        private readonly string _apiVersion;

        public OpenAIServices()
        {
            // Read configuration from environment variables (do not hardcode secrets)
            // Required:
            //  - AZURE_OPENAI_ENDPOINT (e.g., https://YOUR-RESOURCE.openai.azure.com)
            //  - AZURE_OPENAI_KEY
            //  - AZURE_OPENAI_CHAT_DEPLOYMENT (your chat model deployment name)
            var endpointStr = "https://testingopen.openai.azure.com/";
            var apiKey = "";
            _deploymentName = "gpt-4.1";
            _apiVersion = "2024-08-01-preview";

            // if (string.IsNullOrWhiteSpace(endpointStr))
            //     throw new InvalidOperationException("Missing AZURE_OPENAI_ENDPOINT environment variable.");
            // if (string.IsNullOrWhiteSpace(apiKey))
            //     throw new InvalidOperationException("Missing AZURE_OPENAI_KEY environment variable.");
            // if (string.IsNullOrWhiteSpace(_deploymentName))
            //     throw new InvalidOperationException("Missing AZURE_OPENAI_CHAT_DEPLOYMENT environment variable.");

            _endpoint = endpointStr.TrimEnd('/');
            _apiKey = apiKey;
        }

        public async Task<TripRecommendation> GetTripRecommendationsAsync(TripInput input, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(input);

            var systemPrompt =
                "You are a travel-planning assistant. Return strictly JSON following this schema: " +
                "{ \"destinationSummary\": string, " +
                "\"topPlaces\": [ { \"imageUrl\": string, \"name\": string, \"address\": string, \"rating\": number } ], " +
                "\"hotels\": [ { \"imageUrl\": string, \"name\": string, \"address\": string, \"rating\": number } ], " +
                "\"foodSpots\": [ { \"imageUrl\": string, \"name\": string, \"address\": string, \"rating\": number } ] } " +
                "Ensure exactly 5 items in topPlaces, 5 hotels, and 5 foodSpots. Use public image URLs.";

            var userPrompt =
                $"Destination: {input.Destination}\n" +
                $"Dates: {input.StartDate:yyyy-MM-dd} to {input.EndDate:yyyy-MM-dd}\n" +
                $"Trip type: {input.TripType}\n" +
                $"Interests: {string.Join(", ", input.Interests)}\n" +
                "Provide concise, factual data for address and realistic ratings (1.0–5.0).";

            var url = $"{_endpoint}/openai/deployments/{_deploymentName}/chat/completions?api-version={_apiVersion}";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.TryAddWithoutValidation("api-key", _apiKey);

            var payload = new
            {
                messages = new object[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt }
                },
                temperature = 0.3,
                max_tokens = 2400,
                top_p = 1.0
            };
            req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var content = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            if (string.IsNullOrWhiteSpace(content))
                return new TripRecommendation();

            if (content.StartsWith("```") )
            {
                int start = content.IndexOf('{');
                int end = content.LastIndexOf('}');
                if (start >= 0 && end > start)
                    content = content.Substring(start, end - start + 1);
            }

            TripRecommendation result;
            try
            {
                using var parsed = JsonDocument.Parse(content);
                var root = parsed.RootElement;
                result = new TripRecommendation
                {
                    DestinationSummary = TryGetString(root, "destinationSummary", "summary", "description")
                };
                result.TopPlaces = BuildCards(root, "topPlaces", fallbackName: "Attraction");
                result.Hotels = BuildCards(root, "hotels", fallbackName: "Hotel");
                result.FoodSpots = BuildCards(root, "foodSpots", fallbackName: "Food Spot");
            }
            catch
            {
                // Fallback to plain deserialize if strict parse fails
                result = JsonSerializer.Deserialize<TripRecommendation>(content, JsonOptions) ?? new TripRecommendation();
                result.TopPlaces ??= new();
                result.Hotels ??= new();
                result.FoodSpots ??= new();
            }

            // Normalize and provide fallbacks so UI always shows name and address
            static void Normalize(System.Collections.Generic.List<PlaceCard> items, string fallbackNamePrefix)
            {
                if (items == null) return;
                foreach (var it in items)
                {
                    if (it == null) continue;
                    if (string.IsNullOrWhiteSpace(it.Name))
                        it.Name = fallbackNamePrefix;
                    if (string.IsNullOrWhiteSpace(it.Address))
                        it.Address = "Address not available";
                    if (string.IsNullOrWhiteSpace(it.ImageUrl))
                        it.ImageUrl = "https://via.placeholder.com/200x150.png?text=Image";
                    if (it.Rating <= 0)
                        it.Rating = 4.2;
                }
            }

            Normalize(result.TopPlaces, "Attraction");
            Normalize(result.Hotels, "Hotel");
            Normalize(result.FoodSpots, "Food Spot");
            return result;

            static string TryGetString(JsonElement obj, params string[] names)
            {
                foreach (var n in names)
                {
                    if (obj.TryGetProperty(n, out var v))
                    {
                        if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? string.Empty;
                        if (v.ValueKind == JsonValueKind.Number) return v.ToString();
                    }
                }
                return string.Empty;
            }

            static double TryGetDouble(JsonElement obj, params string[] names)
            {
                foreach (var n in names)
                {
                    if (obj.TryGetProperty(n, out var v))
                    {
                        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
                        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), out var ds)) return ds;
                    }
                }
                return 0;
            }

            static System.Collections.Generic.List<PlaceCard> BuildCards(JsonElement root, string arrayName, string fallbackName)
            {
                var list = new System.Collections.Generic.List<PlaceCard>();
                if (!root.TryGetProperty(arrayName, out var arr) || arr.ValueKind != JsonValueKind.Array)
                    return list;
                foreach (var item in arr.EnumerateArray())
                {
                    var card = new PlaceCard
                    {
                        ImageUrl = TryGetString(item, "imageUrl", "imageURL", "image", "photo"),
                        Name = TryGetString(item, "name", "title", "hotelName", "restaurantName"),
                        Address = TryGetString(item, "address", "location", "formattedAddress", "vicinity"),
                        Rating = TryGetDouble(item, "rating", "score", "stars")
                    };
                    if (string.IsNullOrWhiteSpace(card.Name)) card.Name = fallbackName;
                    if (string.IsNullOrWhiteSpace(card.Address)) card.Address = "Address not available";
                    if (string.IsNullOrWhiteSpace(card.ImageUrl)) card.ImageUrl = "https://via.placeholder.com/200x150.png?text=Image";
                    if (card.Rating <= 0) card.Rating = 4.2;
                    list.Add(card);
                }
                return list;
            }
        }

        public async Task<string> GetRawResponseAsync(string systemPrompt, string userPrompt, CancellationToken ct = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(systemPrompt)) systemPrompt = "You are a helpful assistant.";
                if (string.IsNullOrWhiteSpace(userPrompt)) return string.Empty;

                var url = $"{_endpoint}/openai/deployments/{_deploymentName}/chat/completions?api-version={_apiVersion}";
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("api-key", _apiKey);

                var payload = new
                {
                    messages = new object[]
                    {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = userPrompt ?? string.Empty }
                    },
                    temperature = 0.3,
                    max_tokens = 1400,
                    top_p = 1.0
                };
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

                using var resp = await _http.SendAsync(req, ct);
                resp.EnsureSuccessStatusCode();
                using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                var content = doc.RootElement
                    .GetProperty("choices")[0]
                    .GetProperty("message")
                    .GetProperty("content")
                    .GetString();
                return content ?? string.Empty;
            }
            catch (HttpRequestException ex)
            {
                return $"Error: {ex.Message}";
            }
        }
    }
}
