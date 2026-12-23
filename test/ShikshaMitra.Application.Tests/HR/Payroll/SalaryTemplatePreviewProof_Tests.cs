using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
using NSubstitute;
using ShikshaMitra.HR.Payroll.Templates;
using Shouldly;
using Volo.Abp;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.HR.Payroll;

public class SalaryTemplatePreviewProof_Tests
{
	[Fact]
	public void Salary_preview_can_be_validated_by_another_replica_using_the_shared_key_ring()
	{
		var folder = Directory.CreateTempSubdirectory();
		try
		{
			using var key = RSA.Create(2048);
			var request = new CertificateRequest("CN=PayrollFixture", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
			var path = Path.Combine(folder.FullName, "fixture.pfx");
			File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
			var config = new ConfigurationManager
			{
				["DataProtection:SharedDirectory"] = folder.FullName,
				["DataProtection:CertificatePath"] = path,
				["DataProtection:ApplicationName"] = "PayrollFixture"
			};
			ServiceProvider Replica()
			{
				var services = new ServiceCollection();
				SharedDataProtection.Configure(services, config);
				return services.BuildServiceProvider();
			}

			var tenant = Substitute.For<ICurrentTenant>();
			var user = Substitute.For<ICurrentUser>();
			var clock = Substitute.For<IClock>();
			tenant.Id.Returns(Guid.NewGuid());
			user.Id.Returns(Guid.NewGuid());
			clock.Now.Returns(DateTime.UtcNow);
			var inputs = new { StatutoryProfile = "IN-KA" };
			var result = new SalaryTemplateCalculationDto { GrossSalary = 28000m };
			using var first = Replica();
			var writer = new SalaryTemplatePreviewProofService(first.GetRequiredService<IDataProtectionProvider>(), tenant, user, clock);
			var proof = writer.Issue(inputs, result);
			using var second = Replica();
			var reader = new SalaryTemplatePreviewProofService(second.GetRequiredService<IDataProtectionProvider>(), tenant, user, clock);
			reader.Validate(proof.PreviewToken, inputs, result);
			Should.Throw<BusinessException>(() => reader.Validate(proof.PreviewToken, new { StatutoryProfile = "IN-MH" }));
			tenant.Id.Returns(Guid.NewGuid());
			Should.Throw<BusinessException>(() => reader.Validate(proof.PreviewToken, inputs));
			File.ReadAllText(Directory.GetFiles(folder.FullName, "key-*.xml")[0]).ShouldContain("encryptedSecret");
		}
		finally
		{
			folder.Delete(recursive: true);
		}
	}

	[Fact]
	public void Proof_binds_identity_inputs_results_and_expiry_but_allows_completed_retry()
	{
		var tenant = Substitute.For<ICurrentTenant>();
		var user = Substitute.For<ICurrentUser>();
		var clock = Substitute.For<IClock>();
		var tenantId = Guid.NewGuid();
		var userId = Guid.NewGuid();
		tenant.Id.Returns(tenantId);
		user.Id.Returns(userId);
		var now = new DateTime(2026, 9, 21, 10, 0, 0, DateTimeKind.Utc);
		clock.Now.Returns(now);
		var service = new SalaryTemplatePreviewProofService(new EphemeralDataProtectionProvider(), tenant, user, clock);
		var inputs = new { Value = 60m, Month = "2026-09" };
		var result = new SalaryTemplateCalculationDto { GrossSalary = 20000m, GeneratedAt = now };
		var preview = service.Issue(inputs, result);
		preview.ExpiresAt.ShouldBe(now.AddMinutes(30));
		service.Validate(preview.PreviewToken, inputs, result);
		Should.Throw<BusinessException>(() => service.Validate("", inputs));
		Should.Throw<BusinessException>(() => service.Validate(preview.PreviewToken + "modified", inputs));
		Should.Throw<BusinessException>(() => service.Validate(preview.PreviewToken, new { Value = 10m, Month = "2026-09" }));
		tenant.Id.Returns(Guid.NewGuid());
		Should.Throw<BusinessException>(() => service.Validate(preview.PreviewToken, inputs));
		tenant.Id.Returns(tenantId);
		user.Id.Returns(Guid.NewGuid());
		Should.Throw<BusinessException>(() => service.Validate(preview.PreviewToken, inputs));
		user.Id.Returns(userId);
		result.GeneratedAt = now.AddMinutes(1);
		service.Validate(preview.PreviewToken, inputs, result);
		result.GrossSalary++;
		Should.Throw<BusinessException>(() => service.Validate(preview.PreviewToken, inputs, result)).Code
			.ShouldBe("HR:Payroll:SalaryTemplatePreviewChanged");
		clock.Now.Returns(preview.ExpiresAt);
		Should.Throw<BusinessException>(() => service.Validate(preview.PreviewToken, inputs)).Code
			.ShouldBe("HR:Payroll:SalaryTemplatePreviewExpired");
		service.Validate(preview.PreviewToken, inputs, replay: true);
	}
}
