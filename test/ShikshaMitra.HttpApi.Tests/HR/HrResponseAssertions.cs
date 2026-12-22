using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Infrastructure.Auth;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.HR;

internal static class HrResponseAssertions
{
	internal static async Task<long> TenantBlobCountAsync(this ShikshaMitraApiTestFactory factory)
	{
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = factory.Services.CreateScope();
		using var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenantId);
		using var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true);
		var db = await scope.ServiceProvider.GetRequiredService<IDbContextProvider<ShikshaMitraDbContext>>().GetDbContextAsync();
		return await db.Database.SqlQuery<long>(
			$"""SELECT COUNT(*) AS "Value" FROM "AbpBlobs" WHERE "TenantId" = {tenantId}""").SingleAsync();
	}

	internal static async Task ShouldDenyWithoutDataAsync(this Task<HttpResponseMessage> request, string recordField)
	{
		using var response = await request;
		await response.ShouldDenyWithoutDataAsync(recordField);
	}

	internal static async Task ShouldDenyWithoutDataAsync(this HttpResponseMessage response, string recordField)
	{
		response.StatusCode.ShouldBeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
		var body = await response.Content.ReadAsStringAsync();
		if (body.Length == 0) return;
		body.ShouldNotContain(recordField, Case.Insensitive);
		// Unknown tenants are rejected by the host's HTML 404 page before the API middleware runs.
		if (response.Content.Headers.ContentType?.MediaType == "text/html")
		{
			response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
			response.Content.Headers.ContentDisposition.ShouldBeNull();
			return;
		}
		using var problem = JsonDocument.Parse(body);
		problem.RootElement.GetProperty("status").GetInt32().ShouldBe((int)response.StatusCode);
		foreach (var property in problem.RootElement.EnumerateObject())
		{
			property.Name.ShouldBeOneOf("type", "title", "status", "detail", "instance", "errorCode", "traceId", "errors");
		}
	}

	internal static async Task ShouldRejectAsync(this Task<HttpResponseMessage> request, string code,
		HttpStatusCode status = HttpStatusCode.BadRequest)
	{
		using var response = await request;
		await response.ShouldRejectAsync(code, status);
	}

	internal static async Task ShouldRejectAsync(this HttpResponseMessage response, string code,
		HttpStatusCode status = HttpStatusCode.BadRequest)
	{
		response.StatusCode.ShouldBe(status);
		using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		problem.RootElement.GetProperty("errorCode").GetString().ShouldBe(code);
	}

	internal static async Task ShouldRejectFieldsAsync(this HttpResponseMessage response, params string[] fields)
	{
		response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
		problem.RootElement.GetProperty("errorCode").GetString().ShouldBe("VALIDATION_ERROR");
		var errors = problem.RootElement.GetProperty("errors");
		foreach (var field in fields)
		{
			errors.EnumerateObject().ShouldContain(error =>
				string.Equals(error.Name, field, StringComparison.OrdinalIgnoreCase) && error.Value.GetArrayLength() > 0);
		}
	}
}
