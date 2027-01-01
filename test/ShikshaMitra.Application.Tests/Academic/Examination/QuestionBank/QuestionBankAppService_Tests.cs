using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using ShikshaMitra.Academic.QuestionPapers;
using ShikshaMitra.Security.UserScope;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.Users;
using Xunit;

namespace ShikshaMitra.Academic.QuestionBank;

public class QuestionBankAppService_Tests : ShikshaMitraApplicationTestBase<ShikshaMitraApplicationTestModule>
{
	private static readonly Guid TestTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

	private readonly IQuestionBankAppService _questionBankAppService;
	private readonly IRepository<QuestionBankItem, Guid> _questionRepository;
	private readonly ICurrentTenant _currentTenant;

	public QuestionBankAppService_Tests()
	{
		_questionBankAppService = GetRequiredService<IQuestionBankAppService>();
		_questionRepository = GetRequiredService<IRepository<QuestionBankItem, Guid>>();
		_currentTenant = GetRequiredService<ICurrentTenant>();
	}

	[Fact]
	public async Task UpdateQuestionAsync_Should_Persist_Updated_Question_Details()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var createInput = CreateQuestionInput("What is probability?");
			var userId = GetRequiredService<ICurrentUser>().GetId();
			await WithUnitOfWorkAsync(async () =>
			{
				await SaveUserAsync(userId);
				await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
					new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: userId,
						academicYearId: createInput.AcademicYearId), autoSave: true);
				await GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(userId);
			});
			var created = await _questionBankAppService.CreateQuestionAsync(createInput);
			var submitted = await _questionBankAppService.SubmitQuestionAsync(created.Id);

			var updateInput = CreateQuestionInput("What is probability in mathematics?");

			var updated = await _questionBankAppService.UpdateQuestionAsync(submitted.Id, updateInput);

			updated.Id.ShouldBe(created.Id);
			updated.Status.ShouldBe(QuestionStatus.Submitted);
			updated.QuestionText.ShouldBe(updateInput.QuestionText);
			updated.AnswerKey.ShouldBe(updateInput.AnswerKey);
			updated.Options.Count.ShouldBe(2);
			updated.Options[0].OptionText.ShouldBe("a");

			var reloaded = await _questionRepository.GetAsync(created.Id);
			reloaded.QuestionText.ShouldBe(updateInput.QuestionText);
		}
	}

	[Fact]
	public async Task Question_flags_should_match_the_scoped_year_across_pages_and_filters()
	{
		using var tenant = _currentTenant.Change(TestTenantId);
		var user = GetRequiredService<ICurrentUser>().GetId();
		var year = Guid.NewGuid();
		var time = DateTime.UtcNow;
		QuestionBankItem Item(string text) => new(Guid.NewGuid(), TestTenantId, year,
			Guid.NewGuid(), Guid.NewGuid(), text, QuestionType.ShortAnswer, DifficultyLevel.Easy, 5, user,
			QuestionVisibility.Department) { CreationTime = time };
		var repeated = Enumerable.Range(0, 6).Select(_ => Item("Same question")).ToList();
		var single = Item("Unique in scope");
		var archived = Item("Unique in scope");
		archived.IsArchived = true;
		var other = Item("Unique in scope");
		other.AcademicYearId = Guid.NewGuid();
		await WithUnitOfWorkAsync(async () =>
		{
			await SaveUserAsync(user);
			await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
				new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: user, academicYearId: year), autoSave: true);
			await GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(user);
			await _questionRepository.InsertManyAsync([.. repeated, single, archived, other], autoSave: true);
		});

		var input = new QuestionSearchInput { AcademicYearId = year, PageSize = 5, Page = 1, Keyword = "Same" };
		var first = await _questionBankAppService.GetQuestionsAsync(input);
		input.Page = 2;
		var second = await _questionBankAppService.GetQuestionsAsync(input);
		second.Items.Single().DuplicateRisk.ShouldBeTrue();
		var ids = first.Items.Concat(second.Items).Select(x => x.Id).ToArray();
		ids.ShouldBe(repeated.Select(x => x.Id).OrderBy(id => id).ToArray());
		input.Page = 1;
		input.PageSize = 10;
		input.Keyword = null;
		var all = await _questionBankAppService.GetQuestionsAsync(input);
		all.Items.Single(x => x.Id == single.Id).DuplicateRisk.ShouldBeFalse();
		all.Items.Count(x => x.DuplicateRisk).ShouldBe(6);
		input.PageSize = 5;
		input.SortBy = "questionText";
		input.Page = 2;
		var last = await _questionBankAppService.GetQuestionsAsync(input);
		last.Items.Last().Id.ShouldBe(single.Id);
		input.Descending = true;
		input.Page = 1;
		var sorted = await _questionBankAppService.GetQuestionsAsync(input);
		sorted.Items.First().Id.ShouldBe(single.Id);
		sorted.TotalCount.ShouldBe(7);
		input.Keyword = "Unique";
		(await _questionBankAppService.GetQuestionsAsync(input)).Items.Single().Id.ShouldBe(single.Id);
		input.Keyword = null;
		input.SubjectId = repeated[0].SubjectId;
		(await _questionBankAppService.GetQuestionsAsync(input)).Items.Single().DuplicateRisk.ShouldBeTrue();
	}

	[Fact]
	public async Task GetDashboardAsync_Should_Preserve_Duplicate_And_Distinct_Usage_Counts_Within_Scope()
	{
		using (_currentTenant.Change(TestTenantId))
		{
			var userId = Guid.NewGuid();
			var yearId = Guid.NewGuid();
			var hiddenYearId = Guid.NewGuid();
			await WithUnitOfWorkAsync(async () =>
			{
				await SaveUserAsync(userId);
				await GetRequiredService<IRepository<UserScopeAssignment, Guid>>().InsertAsync(
					new UserScopeAssignment(Guid.NewGuid(), TestTenantId, userId: userId, academicYearId: yearId), autoSave: true);
				await GetRequiredService<IUserScopeService>().InvalidateUserScopeCacheAsync(userId);
				QuestionBankItem CreateQuestion(Guid year, string text) => new(Guid.NewGuid(), TestTenantId, year,
					Guid.NewGuid(), Guid.NewGuid(), text, QuestionType.ShortAnswer, DifficultyLevel.Easy, 5, userId, QuestionVisibility.Department);
				var first = CreateQuestion(yearId, "Duplicate question text");
				var second = CreateQuestion(yearId, "Duplicate question text");
				var third = CreateQuestion(yearId, "An approved question");
				third.Status = QuestionStatus.Approved;
				var archived = CreateQuestion(yearId, "An archived question");
				archived.IsArchived = true;
				await _questionRepository.InsertManyAsync([first, second, third, archived, CreateQuestion(hiddenYearId, "Hidden question")], autoSave: true);
				var papers = GetRequiredService<IRepository<QuestionPaper, Guid>>();
				var paper = new QuestionPaper(Guid.NewGuid(), TestTenantId, yearId, first.StandardId, first.SubjectId,
					"Usage benchmark", 5, 60, "Manual");
				await papers.InsertAsync(paper, autoSave: true);
				var paperId = paper.Id;
				var sectionId = Guid.NewGuid();
				paper.Sections.Add(new QuestionPaperSection(sectionId, paperId, "Section", 5, 1));
				paper.Questions.Add(new QuestionPaperQuestion(Guid.NewGuid(), paperId, sectionId, first.Id, 1, 5, 1));
				await papers.UpdateAsync(paper, autoSave: true);
				var usages = GetRequiredService<IRepository<QuestionUsageLog, Guid>>();
				await usages.InsertManyAsync(
				[
					new QuestionUsageLog(Guid.NewGuid(), first.Id, QuestionUsageSource.QuestionPaper, paperId, DateTime.UtcNow, userId),
					new QuestionUsageLog(Guid.NewGuid(), first.Id, QuestionUsageSource.QuestionPaper, paperId, DateTime.UtcNow, userId),
					new QuestionUsageLog(Guid.NewGuid(), first.Id, QuestionUsageSource.Homework, paperId, DateTime.UtcNow, userId)
				], autoSave: true);
			});
			var principal = new ClaimsPrincipal(new ClaimsIdentity(
			[
				new Claim(AbpClaimTypes.UserId, userId.ToString()),
				new Claim(AbpClaimTypes.UserName, $"bank-dashboard-{userId:N}"),
				new Claim(AbpClaimTypes.TenantId, TestTenantId.ToString())
			], "Test"));
			using (GetRequiredService<ICurrentPrincipalAccessor>().Change(principal))
			{
				var dashboard = await _questionBankAppService.GetDashboardAsync(yearId);
				dashboard.TotalQuestions.ShouldBe(3);
				dashboard.DraftQuestions.ShouldBe(2);
				dashboard.ApprovedQuestions.ShouldBe(1);
				dashboard.DuplicateRisk.ShouldBe(2);
				dashboard.NeverUsed.ShouldBe(2);
				var input = new QuestionSearchInput { AcademicYearId = yearId, SortBy = "usedCount", Descending = true };
				var ordered = await _questionBankAppService.GetQuestionsAsync(input);
				ordered.Items.Select(x => x.UsedCount).ShouldBe(new[] { 2, 0, 0 });
				(await _questionBankAppService.GetQuestionAsync(ordered.Items[0].Id)).UsedCount.ShouldBe(2);
				foreach (var field in new[] { "subjectName", "standardName", "chapterName" })
				{
					input.SortBy = field;
					(await _questionBankAppService.GetQuestionsAsync(input)).Items.Count.ShouldBe(3);
				}
				(await _questionBankAppService.GetDashboardAsync(hiddenYearId)).TotalQuestions.ShouldBe(0);
			}
		}
	}

	private Task SaveUserAsync(Guid userId) => GetRequiredService<IRepository<IdentityUser, Guid>>().InsertAsync(
		new IdentityUser(userId, $"bank-{userId:N}", $"{userId:N}@example.test", TestTenantId), autoSave: true);

	private static CreateUpdateQuestionDto CreateQuestionInput(string questionText) =>
		new()
		{
			AcademicYearId = Guid.Parse("3a22d4c9-2a1f-18b8-05f4-4d1bfa053b8e"),
			StandardId = Guid.Parse("3a22d4c9-2a1f-293c-a5b3-132b5e1d3495"),
			SubjectId = Guid.Parse("3a22d4c9-325e-6ec8-c3fa-705931cc6be5"),
			ChapterId = Guid.Parse("3a22da8f-b7df-6cd6-b497-fcfe2ba76b50"),
			TopicName = null,
			QuestionText = questionText,
			QuestionType = QuestionType.McqSingleCorrect,
			DifficultyLevel = DifficultyLevel.Easy,
			BloomLevel = BloomLevel.Remembering,
			Marks = 1,
			NegativeMarks = null,
			AnswerKey = "a",
			LearningOutcome = string.Empty,
			Explanation = string.Empty,
			MarkingScheme = string.Empty,
			Visibility = QuestionVisibility.Department,
			Options =
			[
				new QuestionOptionDto { OptionText = "a", IsCorrect = true, SortOrder = 1 },
				new QuestionOptionDto { OptionText = "b", IsCorrect = false, SortOrder = 2 }
			],
			Tags = []
		};
}
