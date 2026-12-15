using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.HR.ProfessionalManagement;
using ShikshaMitra.Infrastructure.Auth;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TEACHER_PILOT_TEST_POSTGRES")))
	throw new InvalidOperationException("Use a migrated disposable loopback teacher_pilot_tests_* database.");

Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_SHIKSHAMITRA_HTTPAPI_HOST",
	Path.GetFullPath("src/ShikshaMitra.HttpApi.Host"));
await using var factory = new TeacherPerformancePilotApiFactory();
var school = await factory.SeedAsync();
var config = factory.Services.GetRequiredService<IConfiguration>();
config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Mode"] = "Synthetic";
config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Coaching"] = "true";
config[$"TeacherPerformancePilot:Tenants:{school.Tenant:D}:Cpd"] = "true";

using var teacher = CreateClient(school.Teacher.User);
using var mentor = CreateClient(school.Mentor.User);
using var successor = CreateClient(school.Successor.User);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
using var listener = new HttpListener();
listener.Prefixes.Add("http://127.0.0.1:4397/");
listener.Start();
Console.WriteLine("Teacher pilot browser fixture ready on loopback port 4397.");

while (true)
{
	var context = await listener.GetContextAsync();
	try
	{
		var path = context.Request.Url!.AbsolutePath;
		if (path == "/fixture" && context.Request.HttpMethod == "GET")
		{
			context.Response.ContentType = "application/json";
			await JsonSerializer.SerializeAsync(context.Response.OutputStream, school, json);
			continue;
		}

		var client = context.Request.Headers["X-Pilot-Test-Actor"] switch
		{
			"teacher" => teacher,
			"mentor" => mentor,
			"successor" => successor,
			_ => null
		};
		if (client is null || !path.StartsWith("/api/hr/professional-management/pilot/", StringComparison.Ordinal))
		{
			context.Response.StatusCode = 404;
			continue;
		}

		using var request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), context.Request.RawUrl);
		if (context.Request.HasEntityBody)
		{
			request.Content = new StreamContent(context.Request.InputStream);
			request.Content.Headers.ContentType = new("application/json");
		}
		using var response = await client.SendAsync(request);
		context.Response.StatusCode = (int)response.StatusCode;
		context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
		context.Response.Headers["Cache-Control"] = "no-store";
		await response.Content.CopyToAsync(context.Response.OutputStream);
	}
	catch
	{
		context.Response.StatusCode = 500;
	}
	finally
	{
		context.Response.Close();
	}
}

HttpClient CreateClient(Guid userId)
{
	var client = factory.CreateClient();
	client.DefaultRequestHeaders.Add(TestAuthHandler.TestTenantIdHeader, school.Tenant.ToString());
	client.DefaultRequestHeaders.Add(TestAuthHandler.TestUserIdHeader, userId.ToString());
	client.DefaultRequestHeaders.Add(TestAuthHandler.TestRolesHeader, "pilot-staff");
	return client;
}
