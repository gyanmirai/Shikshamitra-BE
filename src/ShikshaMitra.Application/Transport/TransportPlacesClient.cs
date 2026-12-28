using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Volo.Abp.DependencyInjection;

namespace ShikshaMitra.Transport;

/// <summary>Optional server-side Places provider. Its API key is never exposed to the mobile client.</summary>
public sealed class TransportPlacesClient(IHttpClientFactory clients, IConfiguration configuration) : ITransientDependency
{
	private const string PlacesOrigin = "https://places.googleapis.com/v1/places";
	private string? ApiKey => configuration["GoogleMaps:PlacesApiKey"]?.Trim();

	public async Task<MobileTransportPlaceSearchDto> SearchAsync(string query, Guid sessionToken, CancellationToken cancellationToken)
	{
		var key = ApiKey;
		if (string.IsNullOrWhiteSpace(key)) return new(false, []);
		try
		{
			using var client = CreateClient();
			using var request = CreateRequest(HttpMethod.Post, PlacesOrigin + ":autocomplete", key,
				"suggestions.placePrediction.placeId,suggestions.placePrediction.text.text");
			request.Content = JsonContent.Create(new { input = query, sessionToken = sessionToken.ToString() });
			using var response = await client.SendAsync(request, cancellationToken);
			if (!response.IsSuccessStatusCode) return new(false, []);
			using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			var suggestions = new List<MobileTransportPlaceSuggestionDto>();
			if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("suggestions", out var entries) && entries.ValueKind == JsonValueKind.Array)
				foreach (var entry in entries.EnumerateArray())
				{
					if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("placePrediction", out var prediction) || prediction.ValueKind != JsonValueKind.Object ||
						!prediction.TryGetProperty("placeId", out var id) || id.ValueKind != JsonValueKind.String ||
						!prediction.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.Object ||
						!text.TryGetProperty("text", out var label) || label.ValueKind != JsonValueKind.String)
						continue;
					var placeId = id.GetString();
					var name = label.GetString();
					if (!string.IsNullOrWhiteSpace(placeId) && !string.IsNullOrWhiteSpace(name)) suggestions.Add(new(placeId, name));
					if (suggestions.Count == 5) break;
				}
			return new(true, suggestions);
		}
		catch (HttpRequestException) { return new(false, []); }
		catch (JsonException) { return new(false, []); }
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(false, []); }
	}

	public async Task<MobileTransportPlaceDetailDto?> GetDetailsAsync(string placeId, Guid sessionToken, CancellationToken cancellationToken)
	{
		var key = ApiKey;
		if (string.IsNullOrWhiteSpace(key)) return null;
		try
		{
			using var client = CreateClient();
			using var request = CreateRequest(HttpMethod.Get,
				$"{PlacesOrigin}/{Uri.EscapeDataString(placeId)}?sessionToken={sessionToken:D}", key,
				"id,formattedAddress,location");
			using var response = await client.SendAsync(request, cancellationToken);
			if (!response.IsSuccessStatusCode) return null;
			using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			var place = document.RootElement;
			if (place.ValueKind != JsonValueKind.Object || !place.TryGetProperty("formattedAddress", out var address) || address.ValueKind != JsonValueKind.String ||
				!place.TryGetProperty("location", out var location) || location.ValueKind != JsonValueKind.Object || !location.TryGetProperty("latitude", out var latitude) ||
				!location.TryGetProperty("longitude", out var longitude) || latitude.ValueKind != JsonValueKind.Number ||
				longitude.ValueKind != JsonValueKind.Number || !latitude.TryGetDecimal(out var lat) || !longitude.TryGetDecimal(out var lng) ||
				lat is < -90 or > 90 || lng is < -180 or > 180 || string.IsNullOrWhiteSpace(address.GetString())) return null;
			return new(placeId, address.GetString()!, lat, lng);
		}
		catch (HttpRequestException) { return null; }
		catch (JsonException) { return null; }
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
	}

	private HttpClient CreateClient()
	{
		var client = clients.CreateClient("TransportPlaces");
		client.Timeout = TimeSpan.FromSeconds(8);
		client.MaxResponseContentBufferSize = 256 * 1024;
		return client;
	}

	private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string key, string fieldMask)
	{
		var request = new HttpRequestMessage(method, url);
		request.Headers.Add("X-Goog-Api-Key", key);
		request.Headers.Add("X-Goog-FieldMask", fieldMask);
		return request;
	}
}
