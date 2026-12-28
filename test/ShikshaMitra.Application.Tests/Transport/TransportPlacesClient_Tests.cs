using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public class TransportPlacesClient_Tests
{
	[Fact]
	public async Task Search_Should_Support_Unconfigured_Provider_Without_An_External_Request()
	{
		var clients = Substitute.For<IHttpClientFactory>();
		var result = await new TransportPlacesClient(clients, new ConfigurationBuilder().Build())
			.SearchAsync("Navagam", Guid.NewGuid(), CancellationToken.None);
		result.Available.ShouldBeFalse();
		result.Suggestions.ShouldBeEmpty();
		clients.DidNotReceiveWithAnyArgs().CreateClient(default!);
	}

	[Fact]
	public async Task Search_Should_Return_Place_Labels_And_Use_A_Scoped_Field_Mask()
	{
		var token = Guid.NewGuid();
		var clients = CreateFactory(async request =>
		{
			request.Method.ShouldBe(HttpMethod.Post);
			request.RequestUri!.AbsoluteUri.ShouldBe("https://places.googleapis.com/v1/places:autocomplete");
			request.Headers.Contains("X-Goog-Api-Key").ShouldBeTrue();
			request.Headers.Contains("X-Goog-FieldMask").ShouldBeTrue();
			var body = await request.Content!.ReadAsStringAsync();
			body.ShouldContain(token.ToString());
			body.ShouldContain("Navagam");
			return Json("""{"suggestions":[{"placePrediction":{"placeId":"place-1","text":{"text":"Navagam, Surat"}}}]}""");
		});
		var result = await new TransportPlacesClient(clients, Configuration()).SearchAsync("Navagam", token, CancellationToken.None);
		result.Available.ShouldBeTrue();
		result.Suggestions.Count.ShouldBe(1);
		result.Suggestions[0].PlaceId.ShouldBe("place-1");
		result.Suggestions[0].Label.ShouldBe("Navagam, Surat");
	}

	[Fact]
	public async Task Details_Should_Return_Address_And_Coordinates()
	{
		var clients = CreateFactory(request => Task.FromResult(Json("""{"id":"place-1","formattedAddress":"Navagam, Surat","location":{"latitude":21.15,"longitude":72.88}}""")));
		var detail = await new TransportPlacesClient(clients, Configuration()).GetDetailsAsync("place-1", Guid.NewGuid(), CancellationToken.None);
		detail.ShouldNotBeNull();
		detail.GooglePlaceId.ShouldBe("place-1");
		detail.Address.ShouldBe("Navagam, Surat");
		detail.Latitude.ShouldBe(21.15m);
		detail.Longitude.ShouldBe(72.88m);
	}

	private static IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
	{
		["GoogleMaps:PlacesApiKey"] = "test-key"
	}).Build();

	private static IHttpClientFactory CreateFactory(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
	{
		var clients = Substitute.For<IHttpClientFactory>();
		clients.CreateClient(Arg.Any<string>()).Returns(new HttpClient(new Handler(handler)));
		return clients;
	}

	private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
	private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
	{
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => handle(request);
	}
}
