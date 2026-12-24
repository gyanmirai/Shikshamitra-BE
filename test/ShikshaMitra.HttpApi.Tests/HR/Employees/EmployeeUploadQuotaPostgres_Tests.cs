using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ShikshaMitra.HR.Payroll;
using Shouldly;
using Volo.Abp.EntityFrameworkCore;
using Xunit;

namespace ShikshaMitra.HR.Employees;

[Collection(ApiTestCollection.Name)]
public class EmployeeUploadQuotaPostgres_Tests
{
	[PayrollPostgresFact]
	public async Task Public_uploads_share_one_address_budget_across_hosts_even_on_invalid_invitations()
	{
		using var first = new PayrollPostgresTestFactory();
		using var one = first.CreateClient();
		using var second = new AttachedFactory();
		using var two = second.CreateClient();
		const string root = "/api/public/employee-applications";
		foreach (var client in new[] { one, two })
		{
			client.DefaultRequestHeaders.Add("X-Employee-Application-Token", Guid.NewGuid().ToString("N"));
			using var warmup = await client.GetAsync(root);
			warmup.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
		}

		async Task<HttpStatusCode> AttemptAsync(int index)
		{
			var client = index % 2 == 0 ? one : two;
			using var form = new MultipartFormDataContent();
			form.Add(new StringContent("{"), "Data");
			using var response = await client.PostAsync($"{root}/submit", form);
			if (response.StatusCode == HttpStatusCode.TooManyRequests)
				response.Headers.RetryAfter!.Delta.ShouldBe(TimeSpan.FromMinutes(1));
			return response.StatusCode;
		}

		var results = await Task.WhenAll(Enumerable.Range(0, 32).Select(AttemptAsync));
		results.Count(status => status == HttpStatusCode.TooManyRequests).ShouldBe(2);
		results.Count(status => status == HttpStatusCode.BadRequest).ShouldBe(30);
	}

	private sealed class AttachedFactory : PayrollPostgresTestFactory
	{
		protected override bool InitializeTestData => false;
		protected override void ConfigureTestDatabase(IServiceCollection services)
		{
			var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(ConnectionVariable));
			if (connection.Host is not ("127.0.0.1" or "localhost" or "::1") ||
				connection.Database?.StartsWith("payroll_tests_", StringComparison.Ordinal) != true)
				throw new InvalidOperationException("Use a disposable loopback payroll_tests_* database.");
			services.Configure<AbpDbContextOptions>(options => options.Configure(context =>
				context.DbContextOptions.UseNpgsql(connection.ConnectionString)));
		}
	}
}
