using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ShikshaMitra.EntityFrameworkCore;
using ShikshaMitra.Finance.Fees.Charges.Dtos;
using ShikshaMitra.Infrastructure.Auth;
using ShikshaMitra.Security.UserScope;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace ShikshaMitra.Finance.Charges;

/// <summary>
/// Abstract base for all Charge API test classes.
/// Seeds <see cref="ChargeTestHelper"/> defaults from the shared factory
/// and provides convenience methods for common charge lifecycle setups.
/// </summary>
public abstract class ChargeApiTestsBase : ShikshaMitraApiTestBase
{
	protected const string BaseUrl = "/api/charges";
	protected const string ChargeCategoriesUrl = "/api/charge-categories";

	protected ChargeApiTestsBase(ShikshaMitraApiTestFactory factory) : base(factory)
	{
		ChargeTestHelper.DefaultAcademicYearId = factory.SeededAcademicYearId;
		ChargeTestHelper.DefaultBoardId = factory.SeededBoardId;
		ChargeTestHelper.DefaultMediumId = factory.SeededMediumId;
		ChargeTestHelper.DefaultStandardId = factory.SeededStandardId;
		ChargeTestHelper.DefaultDivisionId = factory.SeededDivisionId;
	}

	/// <summary>
	/// Creates a student, an approval-required category, and a charge.
	/// Returns the charge ID and the student's board ID (for filter tests).
	/// </summary>
	protected async Task<(Guid ChargeId, Guid BoardId, Guid EducationMediumId)> CreatePendingChargeAsync()
	{
		var (studentId, boardId) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: true);
		var chargeId = await ChargeTestHelper.CreateChargeAsync(Client, studentId, categoryId);
		return (chargeId, boardId, ChargeTestHelper.DefaultMediumId);
	}

	/// <summary>
	/// Creates a student, a no-approval category, and a charge that is immediately Approved.
	/// </summary>
	protected async Task<Guid> CreateAutoApprovedChargeAsync()
	{
		var (studentId, _) = await ChargeTestHelper.CreateStudentAsync(Client, Factory);
		var categoryId = await ChargeTestHelper.CreateChargeCategoryAsync(Client, isApprovalRequired: false);
		return await ChargeTestHelper.CreateChargeAsync(Client, studentId, categoryId);
	}

	/// <summary>
	/// Reads the current stamp, which update, approve and reject commands must send back.
	/// </summary>
	protected async Task<string> GetConcurrencyStampAsync(Guid chargeId) =>
		(await GetAndReadAsync<ChargeDetailResponse>($"{BaseUrl}/{chargeId}")).Data.ConcurrencyStamp;

	/// <summary>
	/// Charge review is limited to school administrators and the requestor's reporting managers.
	/// Returns a client for a stored administrator other than the default requestor.
	/// </summary>
	protected async Task<HttpClient> CreateReviewerClientAsync()
	{
		var reviewerId = Guid.NewGuid();
		var tenantId = Guid.Parse(TestAuthHandler.TestTenantId);
		using var scope = Factory.Services.CreateScope();
		var services = scope.ServiceProvider;
		using (services.GetRequiredService<ICurrentTenant>().Change(tenantId))
		using (var uow = services.GetRequiredService<IUnitOfWorkManager>().Begin(requiresNew: true))
		{
			var roles = services.GetRequiredService<IRepository<IdentityRole, Guid>>();
			var administrator = await roles.FindAsync(role => role.Name == "admin") ??
				await roles.InsertAsync(new IdentityRole(Guid.NewGuid(), "admin", tenantId), autoSave: true);
			var name = $"charge-reviewer-{reviewerId:N}";
			var reviewer = new IdentityUser(reviewerId, name, $"{name}@example.test", tenantId);
			reviewer.AddRole(administrator.Id);
			var database = services.GetRequiredService<ShikshaMitraDbContext>();
			await database.Set<IdentityUser>().AddAsync(reviewer);
			await database.SaveChangesAsync();
			await services.GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), tenantId, userId: reviewerId, description: "Charge test reviewer scope"));
			await uow.CompleteAsync();
		}
		return CreateClientAs(reviewerId);
	}
}
