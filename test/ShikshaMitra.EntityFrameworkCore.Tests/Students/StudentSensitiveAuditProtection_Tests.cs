using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.Students;
using Shouldly;
using Volo.Abp.Auditing;
using Xunit;

namespace ShikshaMitra.EntityFrameworkCore.Tests.Students;

public class StudentSensitiveAuditProtection_Tests
{
	[Fact]
	public void Student_audit_actions_retain_metadata_without_sensitive_input()
	{
		var audit = new AuditLogInfo
		{
			Actions =
			[
				new AuditLogActionInfo
				{
					ServiceName = "ShikshaMitra.HttpApi.Controllers.Students.Records.StudentRecordInformationController",
					MethodName = "UpdateBankAsync", Parameters = """{"input":{"accountNo":"synthetic-value"}}"""
				},
				new AuditLogActionInfo
				{
					ServiceName = "ShikshaMitra.Controllers.Students.Compliance.StudentIdentityComplianceController",
					MethodName = "UpdateAsync", Parameters = """{"input":{"aadhaarNo":"synthetic-value"}}"""
				},
				new AuditLogActionInfo
				{
					ServiceName = "Unrelated.Service",
					MethodName = "GetAsync", Parameters = """{"id":"unchanged"}"""
				}
			]
		};
		using var services = new ServiceCollection().BuildServiceProvider();
		new StudentSensitiveAuditProtection().PostContribute(new AuditLogContributionContext(services, audit));
		audit.Actions[0].Parameters.ShouldBe("{}");
		audit.Actions[1].Parameters.ShouldBe("{}");
		audit.Actions[0].MethodName.ShouldBe("UpdateBankAsync");
		audit.Actions[2].Parameters.ShouldBe("""{"id":"unchanged"}""");
	}
}
