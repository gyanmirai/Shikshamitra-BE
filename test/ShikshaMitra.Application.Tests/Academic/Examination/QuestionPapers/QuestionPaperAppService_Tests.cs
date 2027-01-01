using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using ShikshaMitra.Academic.QuestionBank;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.Academic.QuestionPapers;

public class QuestionPaperAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private static readonly Guid TestTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
	private readonly IQuestionPaperAppService _questionPaperAppService;
	private readonly IQuestionBankAppService _questionBankAppService;
	private readonly ICurrentTenant _currentTenant;
	private readonly ICurrentPrincipalAccessor _currentPrincipalAccessor;
	private readonly IRepository<UserScopeAssignment, Guid> _scopeRepository;
	private readonly IUserScopeService _userScopeService;

	public QuestionPaperAppService_Tests()
	{
		_questionPaperAppService = GetRequiredService<IQuestionPaperAppService>();
		_questionBankAppService = GetRequiredService<IQuestionBankAppService>();
		_currentTenant = GetRequiredService<ICurrentTenant>();
		_currentPrincipalAccessor = GetRequiredService<ICurrentPrincipalAccessor>();
		_scopeRepository = GetRequiredService<IRepository<UserScopeAssignment, Guid>>();
		_userScopeService = GetRequiredService<IUserScopeService>();
	}

	[Fact]
	public async Task SubmitAsync_Should_Validate_Actual_Blueprint_Distribution_And_Allow_Optional_Rules()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var academicYearId = Guid.NewGuid();
			await SeedAcademicYearScopeAsync(GetRequiredService<ICurrentUser>().GetId(), academicYearId);
			var standardId = Guid.NewGuid();
			var subjectId = Guid.NewGuid();
			var question = await _questionBankAppService.CreateQuestionAsync(new CreateUpdateQuestionDto
			{
				AcademicYearId = academicYearId,
				StandardId = standardId,
				SubjectId = subjectId,
				ChapterId = Guid.NewGuid(),
				QuestionText = "What is photosynthesis?",
				QuestionType = QuestionType.ShortAnswer,
				DifficultyLevel = DifficultyLevel.Medium,
				Marks = 5,
				AnswerKey = "The process plants use to make food.",
				Visibility = QuestionVisibility.Department
			});
			await _questionBankAppService.SubmitQuestionAsync(question.Id);
			(await Should.ThrowAsync<BusinessException>(() => _questionBankAppService.ApproveQuestionAsync(
				question.Id, new QuestionReviewDto { Comment = "Approved" })))
				.Code.ShouldBe("ShikshaMitra.QuestionBank:CannotApproveOwnQuestion");
			(await Should.ThrowAsync<BusinessException>(() => _questionBankAppService.BulkApproveAsync(
				new BulkQuestionReviewDto { QuestionIds = [question.Id] })))
				.Code.ShouldBe("ShikshaMitra.QuestionBank:CannotApproveOwnQuestion");
			await ApproveAsReviewerAsync(question.Id, academicYearId);

			var paper = await _questionPaperAppService.CreatePaperAsync(new CreateUpdateQuestionPaperDto
			{
				AcademicYearId = academicYearId,
				StandardId = standardId,
				SubjectId = subjectId,
				PaperTitle = "Science Quiz",
				TotalMarks = 5,
				DurationMinutes = 30,
				CreationMode = "Manual",
				Sections = [new QuestionPaperSectionDto { SectionName = "Section A", Marks = 5, SortOrder = 1 }]
			});
			await _questionPaperAppService.AddQuestionAsync(paper.Id, new AddPaperQuestionDto
			{
				QuestionPaperSectionId = paper.Sections[0].Id!.Value,
				QuestionBankItemId = question.Id,
				QuestionNumber = 1,
				Marks = 5,
				SortOrder = 1
			});
			await _questionPaperAppService.SaveBlueprintAsync(paper.Id, new QuestionPaperBlueprintDto
			{
				QuestionPaperId = paper.Id,
				TotalMarks = 5
			});

			(await _questionPaperAppService.ValidateBlueprintAsync(paper.Id)).IsValid.ShouldBeTrue();
			await _questionPaperAppService.SaveBlueprintAsync(paper.Id, new QuestionPaperBlueprintDto
			{
				QuestionPaperId = paper.Id,
				TotalMarks = 5,
				ChapterRules = [new BlueprintChapterRuleDto { ChapterId = Guid.NewGuid(), Marks = 5, NumberOfQuestions = 1 }],
				DifficultyRules = [new BlueprintDifficultyRuleDto { DifficultyLevel = DifficultyLevel.Hard, Percentage = 100 }],
				BloomRules = [new BlueprintBloomRuleDto { BloomLevel = BloomLevel.Creating, Percentage = 100 }]
			});
			var invalid = await _questionPaperAppService.ValidateBlueprintAsync(paper.Id);
			invalid.IsValid.ShouldBeFalse();
			invalid.Errors.ShouldContain(error => error.Contains("requires 5 marks"));
			invalid.Errors.ShouldContain(error => error.Contains("requires 1 question(s)"));
			invalid.Errors.ShouldContain(error => error.Contains("Difficulty Hard"));
			invalid.Errors.ShouldContain(error => error.Contains("Bloom level Creating"));
			(await Should.ThrowAsync<BusinessException>(() => _questionPaperAppService.SubmitAsync(paper.Id)))
				.Code.ShouldBe("ShikshaMitra.QuestionPapers:InvalidBlueprint");

			await _questionPaperAppService.SaveBlueprintAsync(paper.Id, new QuestionPaperBlueprintDto
			{
				QuestionPaperId = paper.Id,
				TotalMarks = 5
			});

			var submitted = await _questionPaperAppService.SubmitAsync(paper.Id);

			submitted.Status.ShouldBe(QuestionPaperStatus.Submitted);
		}
	}

	[Fact]
	public async Task GetPapersAsync_Should_Return_Paginated_Papers_For_Academic_Year()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var academicYearId = Guid.NewGuid();
			await SeedAcademicYearScopeAsync(GetRequiredService<ICurrentUser>().GetId(), academicYearId);
			var paper = await _questionPaperAppService.CreatePaperAsync(new CreateUpdateQuestionPaperDto
			{
				AcademicYearId = academicYearId,
				StandardId = Guid.NewGuid(),
				SubjectId = Guid.NewGuid(),
				PaperTitle = "Science Midterm",
				TotalMarks = 25,
				DurationMinutes = 60,
				CreationMode = "Manual"
			});

			var result = await _questionPaperAppService.GetPapersAsync(new QuestionPaperSearchInput
			{
				AcademicYearId = academicYearId,
				Page = 1,
				PageSize = 50
			});

			result.TotalCount.ShouldBe(1);
			result.CurrentPage.ShouldBe(1);
			result.PageSize.ShouldBe(50);
			result.Items.Count.ShouldBe(1);
			result.Items[0].Id.ShouldBe(paper.Id);
		}
	}

	[Fact]
	public async Task GetPaperAsync_Should_Populate_Question_Text_From_Question_Bank()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var academicYearId = Guid.NewGuid();
			await SeedAcademicYearScopeAsync(GetRequiredService<ICurrentUser>().GetId(), academicYearId);
			var standardId = Guid.NewGuid();
			var subjectId = Guid.NewGuid();
			const string questionText = "How might eating quickly affect digestion?";

			var question = await _questionBankAppService.CreateQuestionAsync(new CreateUpdateQuestionDto
			{
				AcademicYearId = academicYearId,
				StandardId = standardId,
				SubjectId = subjectId,
				ChapterId = Guid.NewGuid(),
				QuestionText = questionText,
				QuestionType = QuestionType.ShortAnswer,
				DifficultyLevel = DifficultyLevel.Medium,
				Marks = 5,
				AnswerKey = "Chewing helps break food down and mix it with saliva.",
				Visibility = QuestionVisibility.Department
			});
			await _questionBankAppService.SubmitQuestionAsync(question.Id);
			await ApproveAsReviewerAsync(question.Id, academicYearId);

			var paper = await _questionPaperAppService.CreatePaperAsync(new CreateUpdateQuestionPaperDto
			{
				AcademicYearId = academicYearId,
				StandardId = standardId,
				SubjectId = subjectId,
				PaperTitle = "Science Midterm",
				TotalMarks = 5,
				DurationMinutes = 60,
				CreationMode = "Manual",
				Sections = [new QuestionPaperSectionDto { SectionName = "Section A", Marks = 5, SortOrder = 1 }]
			});
			var sectionId = paper.Sections[0].Id!.Value;
			await _questionPaperAppService.AddQuestionAsync(paper.Id, new AddPaperQuestionDto
			{
				QuestionPaperSectionId = sectionId,
				QuestionBankItemId = question.Id,
				QuestionNumber = 1,
				Marks = 5,
				SortOrder = 1
			});

			var result = await _questionPaperAppService.GetPaperAsync(paper.Id);
			var preview = await _questionPaperAppService.GetPreviewAsync(paper.Id);

			result.Questions.Count.ShouldBe(1);
			result.Questions[0].QuestionBankItemId.ShouldBe(question.Id);
			result.Questions[0].QuestionText.ShouldBe(questionText);
			preview.Paper.Questions[0].QuestionText.ShouldBe(questionText);
			preview.PrintHtml.ShouldContain(questionText);
		}
	}

	[Fact]
	public async Task UpdatePaperAsync_Should_Update_Tracked_Section_In_Place()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var academicYearId = Guid.NewGuid();
			var standardId = Guid.NewGuid();
			var subjectId = Guid.NewGuid();
			var userId = Guid.NewGuid();
			await SeedAcademicYearScopeAsync(userId, academicYearId);

			using (_currentPrincipalAccessor.Change(BuildPrincipal(userId)))
			{
				var paper = await _questionPaperAppService.CreatePaperAsync(new CreateUpdateQuestionPaperDto
				{
					AcademicYearId = academicYearId,
					StandardId = standardId,
					SubjectId = subjectId,
					PaperTitle = "Gujarati Test",
					TotalMarks = 50,
					DurationMinutes = 120,
					CreationMode = "Manual",
					Sections = [new QuestionPaperSectionDto
					{
						SectionName = "Section A",
						Marks = 50,
						SortOrder = 1
					}]
				});
				var sectionId = paper.Sections[0].Id!.Value;

				var updated = await _questionPaperAppService.UpdatePaperAsync(paper.Id, new CreateUpdateQuestionPaperDto
				{
					AcademicYearId = academicYearId,
					StandardId = standardId,
					SubjectId = subjectId,
					PaperTitle = "Gujarati Test Updated",
					TotalMarks = 50,
					DurationMinutes = 120,
					CreationMode = "Manual",
					Sections = [new QuestionPaperSectionDto
					{
						Id = sectionId,
						SectionName = "Main Section",
						Marks = 50,
						SortOrder = 1,
						Instructions = "Answer every question."
					}]
				});

				updated.Sections.Count.ShouldBe(1);
				updated.Sections[0].Id.ShouldBe(sectionId);
				updated.Sections[0].SectionName.ShouldBe("Main Section");
				updated.Sections[0].Instructions.ShouldBe("Answer every question.");
			}
		}
	}

	[Fact]
	public async Task GetDashboardAsync_Should_Aggregate_Only_Papers_In_The_Users_Academic_Year_Scope()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var userId = Guid.NewGuid();
			var academicYearId = Guid.NewGuid();
			var hiddenYearId = Guid.NewGuid();
			await SeedAcademicYearScopeAsync(userId, academicYearId);
			await WithUnitOfWorkAsync(async () =>
			{
				var repository = GetRequiredService<IRepository<QuestionPaper, Guid>>();
				await repository.InsertManyAsync(
				[
					new QuestionPaper(Guid.NewGuid(), TestTenantId, academicYearId, Guid.NewGuid(), Guid.NewGuid(), "Draft", 10, 30, "Manual"),
					new QuestionPaper(Guid.NewGuid(), TestTenantId, academicYearId, Guid.NewGuid(), Guid.NewGuid(), "Approved", 10, 30, "Manual")
						{ Status = QuestionPaperStatus.Approved },
					new QuestionPaper(Guid.NewGuid(), TestTenantId, hiddenYearId, Guid.NewGuid(), Guid.NewGuid(), "Hidden", 10, 30, "Manual")
				], autoSave: true);
			});

			using (_currentPrincipalAccessor.Change(BuildPrincipal(userId)))
			{
				var dashboard = await _questionPaperAppService.GetDashboardAsync(academicYearId);
				dashboard.TotalPapers.ShouldBe(2);
				dashboard.DraftPapers.ShouldBe(1);
				dashboard.ApprovedPapers.ShouldBe(1);
				dashboard.MissingQuestions.ShouldBe(2);
				var hiddenDashboard = await _questionPaperAppService.GetDashboardAsync(hiddenYearId);
				hiddenDashboard.TotalPapers.ShouldBe(0);
				hiddenDashboard.MissingQuestions.ShouldBe(0);
			}
		}
	}

	[Fact]
	public async Task GenerateAsync_Should_Regenerate_And_Reuse_Removed_Question_Positions()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var academicYearId = Guid.NewGuid();
			await SeedAcademicYearScopeAsync(GetRequiredService<ICurrentUser>().GetId(), academicYearId);
			var standardId = Guid.NewGuid();
			var subjectId = Guid.NewGuid();
			var question = await _questionBankAppService.CreateQuestionAsync(new CreateUpdateQuestionDto
			{
				AcademicYearId = academicYearId, StandardId = standardId, SubjectId = subjectId,
				ChapterId = Guid.NewGuid(), QuestionText = "What is a fraction?",
				QuestionType = QuestionType.ShortAnswer, DifficultyLevel = DifficultyLevel.Medium,
				Marks = 5, AnswerKey = "A part of a whole.", Visibility = QuestionVisibility.Department
			});
			await _questionBankAppService.SubmitQuestionAsync(question.Id);
			await ApproveAsReviewerAsync(question.Id, academicYearId);
			var paper = await _questionPaperAppService.CreatePaperAsync(new CreateUpdateQuestionPaperDto
			{
				AcademicYearId = academicYearId, StandardId = standardId, SubjectId = subjectId,
				PaperTitle = "Fraction quiz", TotalMarks = 5, DurationMinutes = 30, CreationMode = "Automatic",
				Sections = [new QuestionPaperSectionDto { SectionName = "Section A", Marks = 5, SortOrder = 1 }]
			});
			await _questionPaperAppService.SaveBlueprintAsync(paper.Id, new QuestionPaperBlueprintDto
			{
				QuestionPaperId = paper.Id, TotalMarks = 5
			});

			var first = (await _questionPaperAppService.GenerateAsync(paper.Id)).Questions.ShouldHaveSingleItem();
			var regenerated = (await _questionPaperAppService.GenerateAsync(paper.Id)).Questions.ShouldHaveSingleItem();
			regenerated.Id.ShouldNotBe(first.Id);
			regenerated.QuestionBankItemId.ShouldBe(question.Id);
			regenerated.QuestionNumber.ShouldBe(1);
			(await _questionPaperAppService.RemoveQuestionAsync(paper.Id, regenerated.Id)).Questions.ShouldBeEmpty();

			var restored = (await _questionPaperAppService.GenerateAsync(paper.Id)).Questions.ShouldHaveSingleItem();
			restored.Id.ShouldNotBe(regenerated.Id);
			var persisted = (await _questionPaperAppService.GetPaperAsync(paper.Id)).Questions.ShouldHaveSingleItem();
			persisted.Id.ShouldBe(restored.Id);
			persisted.Marks.ShouldBe(5);
		}
	}

	private async Task ApproveAsReviewerAsync(Guid questionId, Guid academicYearId)
	{
		var reviewer = Guid.NewGuid();
		await SeedAcademicYearScopeAsync(reviewer, academicYearId);
		using (_currentPrincipalAccessor.Change(BuildPrincipal(reviewer)))
		{
			var approved = await _questionBankAppService.ApproveQuestionAsync(
				questionId, new QuestionReviewDto { Comment = "Approved for paper" });
			approved.Status.ShouldBe(QuestionStatus.Approved);
		}
	}

	private async Task SeedAcademicYearScopeAsync(Guid userId, Guid academicYearId)
	{
		await WithUnitOfWorkAsync(async () =>
		{
			var users = GetRequiredService<IIdentityUserRepository>();
			if (await users.FindAsync(userId) == null)
				await users.InsertAsync(new IdentityUser(userId, $"review-{userId:N}", $"{userId:N}@test.local", TestTenantId), autoSave: true);

			await _scopeRepository.InsertAsync(
				new UserScopeAssignment(
					Guid.NewGuid(),
					_currentTenant.Id,
					userId: userId,
					academicYearId: academicYearId,
					description: "Question paper section reconciliation regression test"),
				autoSave: true);

			await _userScopeService.InvalidateUserScopeCacheAsync(userId);
		});
	}

	private ClaimsPrincipal BuildPrincipal(Guid userId)
	{
		var claims = new List<Claim>
		{
			new(AbpClaimTypes.UserId, userId.ToString()),
			new(AbpClaimTypes.UserName, $"question-paper-{userId:N}"),
			new(AbpClaimTypes.Email, $"question-paper-{userId:N}@test.local"),
			new(AbpClaimTypes.TenantId, TestTenantId.ToString())
		};

		return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
	}
}
