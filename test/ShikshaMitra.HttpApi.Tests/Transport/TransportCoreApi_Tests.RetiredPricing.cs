using System;
using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace ShikshaMitra.Transport;

public partial class TransportCoreApi_Tests
{
	[Fact]
	public async Task Legacy_Pricing_And_Finance_Posting_Endpoints_Should_Be_Retired()
	{
		var mediumId = Factory.SeededMediumId;
		var scope = $"?academicMediumId={mediumId}";

		var listRules = await Client.GetAsync("/api/transport/fare-rules" + scope);
		var setup = await Client.PostAsJsonAsync("/api/transport/fee-configuration" + scope, new { });
		var preview = await Client.PostAsJsonAsync("/api/transport/fees/runs/preview" + scope, new { });
		var create = await Client.PostAsJsonAsync("/api/transport/fees/runs" + scope, new { });
		var post = await Client.PostAsJsonAsync($"/api/transport/fees/runs/{Guid.NewGuid()}/post-finance" + scope, new { });

		listRules.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		setup.StatusCode.ShouldBe(HttpStatusCode.NotFound);
		preview.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
		create.StatusCode.ShouldBe(HttpStatusCode.MethodNotAllowed);
		post.StatusCode.ShouldBe(HttpStatusCode.NotFound);
	}
}
