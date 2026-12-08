using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ShikshaMitra.Students.StudentEnrollments.Onboarding;
using Volo.Abp;

namespace ShikshaMitra.EntityFrameworkCore;

public partial class ShikshaMitraDbContext
{
	private int SaveGrNumberChanges(bool acceptAllChangesOnSuccess)
	{
		try { return base.SaveChanges(acceptAllChangesOnSuccess); }
		catch (DbUpdateException exception) when (IsGrNumberCollision(exception))
		{
			throw TranslateGrNumberCollision(exception);
		}
	}

	private async Task<int> SaveGrNumberChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
	{
		try { return await SaveSubmissionChangesAsync(acceptAllChangesOnSuccess, cancellationToken); }
		catch (DbUpdateException exception) when (IsGrNumberCollision(exception))
		{
			throw TranslateGrNumberCollision(exception);
		}
	}

	private static bool IsGrNumberCollision(DbUpdateException exception) => exception.InnerException is PostgresException
	{
		SqlState: PostgresErrorCodes.UniqueViolation,
		ConstraintName: "UX_StudentGrNumberScope" or "UX_StudentGrScopeSectionChange" or "UX_StudentGrScopeBoardChange"
	};

	private static BusinessException TranslateGrNumberCollision(DbUpdateException exception) =>
		((PostgresException)exception.InnerException!).ConstraintName switch
		{
			"UX_StudentGrScopeSectionChange" => new BusinessException(StudentOnboardingErrorCodes.GrScopeConflict, innerException: exception)
				.WithData("Reason", "This change would put students with the same GR number in one section."),
			"UX_StudentGrScopeBoardChange" => new BusinessException(StudentOnboardingErrorCodes.GrScopeConflict, innerException: exception)
				.WithData("Reason", "This board has assigned or reserved GR numbers. Review its numbering scope before changing the board."),
			_ => new BusinessException(StudentOnboardingErrorCodes.IdentifierAlreadyAllocated, innerException: exception)
		};
}
