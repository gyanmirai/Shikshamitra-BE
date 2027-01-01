using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace ShikshaMitra.HR.Seeders;

public class SecurityReleaseWorkflow_Tests
{
	[Fact]
	public void Deployment_Preserves_Main_Only_Release_Contract()
	{
		var root = FindRepositoryRoot();
		var workflow = ReadWorkflow(root, "deploy.yml");
		Assert.Matches(@"\A\s*push:\s*branches:\s*\[['""]main['""]\]\s*workflow_dispatch:\s*\z", ReadTopLevelBlock(workflow, "on"));
		AssertEveryJobRequiresMain(workflow);
		// All checks run locally, so the workflow must not start them or wait for them.
		Assert.DoesNotMatch(@"(?m)^    (security|hr-release):", workflow);
		Assert.DoesNotMatch(@"(?m)^\s+needs:", workflow);
		Assert.Matches(@"(?m)^    build-and-deploy:\r?\n        if: github\.ref == 'refs/heads/main'\s*$", workflow);
		var concurrency = ReadTopLevelBlock(workflow, "concurrency");
		Assert.Contains("group: deploy-backend-${{ github.ref }}", concurrency);
		Assert.Contains("cancel-in-progress: false", concurrency);
		Assert.Contains("AZURE_WEBAPP_NAME: shikshamitra-dev", workflow);
		Assert.Contains("DOTNET_VERSION: '10.0.x'", workflow);
		Assert.Contains("dotnet-version: ${{ env.DOTNET_VERSION }}", workflow);
		Assert.Contains("[[ \"$sdk_version\" == 10.0.* ]]", workflow);
		Assert.Contains("ASPNETCORE_ENVIRONMENT: Staging", workflow);
		Assert.Contains("DOTNET_ENVIRONMENT: Staging", workflow);
		Assert.Contains("DOTNET_USELAUNCHSETTINGS: '0'", workflow);
		Assert.Contains("SeedTestLogins: 'true'", workflow);
		Assert.Single(Regex.Matches(workflow, "ShikshaMitra__Seeders__"));
		Assert.Matches(@"(?m)Run DbMigrator\r?\n\s+if: github\.event_name == 'workflow_dispatch'\r?\n\s+env:\r?\n\s+ConnectionStrings__Default:[^\r\n]+\r?\n\s+ShikshaMitra__Seeders__Enabled: 'false'\r?$", workflow);
		Assert.Contains("dotnet tool install -g Volo.Abp.Cli --version 10.7.1", workflow);
		Assert.Contains("abp install-libs", workflow);
		Assert.Contains("dotnet build --configuration Release", workflow);
		Assert.DoesNotMatch(@"(?m)^\s*(run:\s*)?dotnet test\b", workflow);
		Assert.Contains("dotnet publish src/ShikshaMitra.HttpApi.Host -c Release -o ./publish", workflow);
		Assert.Contains("./scripts/deployment/Get-AzureScmConnection.ps1 -ExpectedSiteName '${{ env.AZURE_WEBAPP_NAME }}'", workflow);
		Assert.Contains("dotnet run --configuration Release --no-launch-profile", workflow);
		Assert.Contains("ConnectionStrings__Default: ${{ secrets.DB_CONNECTION_STRING }}", workflow);
		Assert.Contains("uses: azure/webapps-deploy@v3", workflow);
		Assert.Contains("publish-profile: ${{ secrets.AZURE_WEBAPP_PUBLISH_PROFILE }}", workflow);
		Assert.Contains("package: ./publish", workflow);
		Assert.Contains("https://stage-api.gyanmirai.in/.well-known/openid-configuration", workflow);
		Assert.Contains("./scripts/deployment/Get-AzureStartupDiagnostics.ps1", workflow);
		Assert.Contains("if: failure() && github.event_name == 'workflow_dispatch' && steps.deploy.outcome == 'success'", workflow);
		foreach (var step in new[]
		{
			"Validate Azure publish profile", "Diagnose an existing production startup failure", "Run DbMigrator",
			"Deploy to Azure Web App", "Verify deployed API startup"
		})
		{
			Assert.Matches($@"(?m)^\s+- name: {Regex.Escape(step)}\r?\n\s+if: github\.event_name == 'workflow_dispatch'\s*$", workflow);
		}
		AssertStepsInOrder(workflow,
			"Validate Azure publish profile", "Diagnose an existing production startup failure", "Setup .NET",
			"Verify selected .NET SDK", "Restore", "Install ABP CLI", "Download ABP libraries", "Build",
			"Publish", "Run DbMigrator", "Deploy to Azure Web App",
			"Verify deployed API startup", "Collect Azure startup diagnostics");
	}

	private static void AssertStepsInOrder(string workflow, params string[] steps)
	{
		var previous = -1;
		foreach (var step in steps)
		{
			var match = Regex.Match(workflow, $@"(?m)^\s+- name: {Regex.Escape(step)}[ \t]*\r?$");
			Assert.True(match.Success && match.Index > previous, $"Unexpected position for deployment step '{step}'.");
			previous = match.Index;
		}
	}

	[Fact]
	public void Security_Workflow_Allows_Read_Only_Main_Pull_Requests_And_Main_Calls()
	{
		var root = FindRepositoryRoot();
		var security = ReadWorkflow(root, "security-regression.yml");
		Assert.Matches(@"\A\s*workflow_call:\s*pull_request:\s*branches:\s*\[main\]\s*\z", ReadTopLevelBlock(security, "on"));
		AssertEveryJobRequiresMain(security, allowSecurityReview: true);
		Assert.Matches(@"\A\s*contents: read\s*\z", ReadTopLevelBlock(security, "permissions"));
		Assert.DoesNotContain("secrets.", security);
		Assert.DoesNotContain("pull_request_target", security);
		Assert.DoesNotContain(": write", security);
		Assert.Contains("source-security:", security);
		Assert.Contains("--redact=100", security);
		Assert.Contains("NuGetAuditMode=all", security);
		Assert.Contains("AnalysisModeSecurity: All", security);
		Assert.Equal(2, Regex.Matches(security, "persist-credentials: false").Count);
		Assert.Contains("if: github.ref == 'refs/heads/main' && (failure() || cancelled())", security);
		Assert.Matches(@"(?m)^\s+security-backend:\s*$", security);
		using var globalJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "global.json")));
		var sdk = globalJson.RootElement.GetProperty("sdk");
		Assert.Equal("10.0.405", sdk.GetProperty("version").GetString());
		Assert.Equal("latestFeature", sdk.GetProperty("rollForward").GetString());
		Assert.False(sdk.GetProperty("allowPrerelease").GetBoolean());
		Assert.Contains("dotnet-version: '10.0.x'", security);
		Assert.Contains("[[ \"$sdk_version\" == 10.0.* ]]", security);
		Assert.Contains("DOTNET_GCHeapCount: '2'", security);
		Assert.Contains("dotnet build --configuration Release --no-restore -m:1 -p:UseSharedCompilation=false test/ShikshaMitra.EntityFrameworkCore.Tests", security);
		Assert.Contains("dotnet build --configuration Release --no-restore -m:1 -p:UseSharedCompilation=false test/ShikshaMitra.HttpApi.Tests", security);
		var runner = File.ReadAllText(Path.Combine(root, "scripts", "testing", "run-security-tests.py"));
		Assert.Contains("\"dotnet\", \"test\", args.project, \"-c\", \"Release\", \"--no-build\"", runner);
		Assert.Contains("check_results(report, names)", runner);
		Assert.DoesNotContain("dotnet test ", security);
		var checkedSuites = Regex.Matches(security, @"python3 scripts/testing/run-security-tests\.py test/\S+\s+(?:--report (?:http|application)\s+)?--filter ");
		Assert.NotEmpty(checkedSuites);
		Assert.Equal(Regex.Matches(security, "--filter ").Count, checkedSuites.Count);
		Assert.Contains("--filter \"FullyQualifiedName~CanonicalStudentFeeAssignmentPostgres_Tests|FullyQualifiedName~LegacyMigrationBaselineBridge_Tests\"", security);
		Assert.Contains("--filter \"FullyQualifiedName~EsiFullDemoConfigurationSeederContributor_Integration_Tests\"", security);
		Assert.Contains("FullyQualifiedName~SecurityReleaseWorkflow_Tests", security);
		Assert.Contains("FullyQualifiedName~SecurityPermissionSeeder_Tests", security);
		Assert.Contains("FullyQualifiedName~RolesSeederContributor_Tests", security);
		Assert.Contains("FullyQualifiedName~PermissionConsistencyApi_Tests", security);
		Assert.Contains("FullyQualifiedName~PermissionConsistencyPostgres_Tests", security);
		Assert.Contains("FullyQualifiedName~Hierarchy_meets_query_and_latency_budget", security);
		Assert.Contains("image: postgres:17", security);
		Assert.Contains("SECURITY_INTEGRATION_POSTGRES:", security);
		Assert.Contains("SECURITY_TEST_POSTGRES:", security);
		Assert.Contains("FINANCE_MIGRATION_TEST_POSTGRES:", security);
	}

	private static string FindRepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
	{
		var directory = new DirectoryInfo(File.Exists(sourceFile) ? Path.GetDirectoryName(sourceFile)! : AppContext.BaseDirectory);
		while (directory != null && !File.Exists(Path.Combine(directory.FullName, ".github", "workflows", "deploy.yml")))
			directory = directory.Parent;
		Assert.NotNull(directory);
		return directory.FullName;
	}

	private static string ReadWorkflow(string root, string fileName) =>
		File.ReadAllText(Path.Combine(root, ".github", "workflows", fileName));

	private static string ReadTopLevelBlock(string workflow, string key)
	{
		var block = Regex.Match(workflow, $@"(?m)^{Regex.Escape(key)}:[ \t]*\r?\n(?<body>(?:[ \t]+[^\r\n]*\r?\n|\r?\n)*)");
		Assert.True(block.Success, $"Workflow must define a top-level '{key}' mapping.");
		return block.Groups["body"].Value;
	}

	private static void AssertEveryJobRequiresMain(string workflow, bool allowSecurityReview = false)
	{
		var jobs = ReadTopLevelBlock(workflow, "jobs");
		var firstJob = Regex.Match(jobs, @"(?m)^(?<indent> +)[\w-]+:[ \t]*\r?$");
		Assert.True(firstJob.Success, "Workflow must define at least one job.");
		var indentation = firstJob.Groups["indent"].Value;
		var jobBlocks = Regex.Matches(jobs,
			$@"(?m)^{indentation}(?<name>[\w-]+):[ \t]*\r?\n(?<body>(?:(?:{indentation} +)[^\r\n]*(?:\r?\n|\z)|\r?\n)*)");
		Assert.NotEmpty(jobBlocks);
		foreach (Match job in jobBlocks)
		{
			var body = job.Groups["body"].Value;
			var firstProperty = Regex.Match(body, @"(?m)^(?<indent> +)[\w-]+:");
			Assert.True(firstProperty.Success, $"Job '{job.Groups["name"].Value}' must define job properties.");
			var condition = "github.ref == 'refs/heads/main'";
			if (allowSecurityReview)
				condition += " || (github.event_name == 'pull_request' && github.base_ref == 'main')";
			Assert.Matches($@"(?m)^{firstProperty.Groups["indent"].Value}if: {Regex.Escape(condition)}[ \t]*\r?$", body);
		}
	}
}
