using System;
using System.Linq;
using System.Threading.Tasks;
using ShikshaMitra.Academic.Curriculum;
using ShikshaMitra.Academic.Curriculum.Settings;
using ShikshaMitra.Academic.Syllabus;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;

namespace ShikshaMitra.Academic.Mobile;

public partial class MobileSyllabusAppService
{
	private sealed class ResourceListRow
	{
		public Guid Id { get; set; }
		public Guid ChapterId { get; set; }
		public int ChapterNumber { get; set; }
		public string ChapterName { get; set; } = "";
		public string Title { get; set; } = "";
		public string? Topic { get; set; }
		public string ResourceType { get; set; } = "";
		public string FileName { get; set; } = "";
		public string? ContentType { get; set; }
		public long Size { get; set; }
		public DateTime? PublishedAt { get; set; }
		public DateTimeOffset? UploadedAt { get; set; }
		public bool IsLegacy { get; set; }
	}

	private async Task<IQueryable<AssignedSubjectChapter>> VisibleChaptersAsync(MobilePlacement p, Guid[] assignedIds) =>
		(await chapters.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && Enumerable.Contains(assignedIds, x.AssignedSubjectId) &&
			(x.PublishStatus == "Published" || x.PublishStatus == "published") &&
			(x.Visibility == "Students" || p.IsGuardian && x.Visibility == "Parents" || x.Visibility == "All"));

	private async Task<IQueryable<LearningResource>> PublishedResourcesAsync(MobilePlacement p, Guid subjectId) =>
		(await resources.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id && x.StandardId == p.StandardId && x.SubjectId == subjectId &&
			(!x.DivisionId.HasValue || x.DivisionId == p.DivisionId) && x.Status == LearningResourceStatus.Published &&
			(x.Visibility == LearningResourceVisibility.Students || x.Visibility == LearningResourceVisibility.Public));

	public async Task<MobilePage<MobileSubjectResourceDto>> GetSubjectResourcesAsync(Guid subjectId, MobileListInput input)
	{
		var p = await context.ResolveAsync(input);
		if (input.PageNumber < 1 || input.PageSize is < 1 or > 100)
			throw MobileAcademicContextAppService.Invalid("Supply a valid page and a page size between 1 and 100.");
		var ids = (await context.GetSubjectsAsync(p)).Where(x => x.SubjectId == subjectId).Select(x => x.Id).ToArray();
		if (ids.Length == 0) throw new EntityNotFoundException(typeof(Subject), subjectId);
		var visibleChapters = await VisibleChaptersAsync(p, ids);
		var published = await PublishedResourcesAsync(p, subjectId);
		var modern = from resource in published
			join chapter in visibleChapters on resource.ChapterId equals chapter.Id
			select new ResourceListRow
			{
				Id = resource.Id, ChapterId = chapter.Id, ChapterName = chapter.ChapterName, ChapterNumber = chapter.ChapterNumber,
				Title = resource.Title, Topic = resource.Topic, ResourceType = resource.ResourceType,
				FileName = resource.FileName, ContentType = resource.ContentType, Size = resource.Size,
				PublishedAt = resource.PublishedAt, UploadedAt = null, IsLegacy = false
			};
		var legacy = from document in (await documents.GetQueryableAsync()).Where(x => x.TenantId == CurrentTenant.Id)
			join chapter in visibleChapters on document.ChapterId equals (Guid?)chapter.Id
			where document.AssignedSubjectId == chapter.AssignedSubjectId
			select new ResourceListRow
			{
				Id = document.Id, ChapterId = chapter.Id, ChapterName = chapter.ChapterName, ChapterNumber = chapter.ChapterNumber,
				Title = document.BlobName, Topic = null, ResourceType = "Document",
				FileName = document.BlobName, ContentType = null, Size = 0,
				PublishedAt = null, UploadedAt = document.UploadedAt, IsLegacy = true
			};
		// Scope and count both sources in the database. Legacy documents use their original stored IDs.
		var query = modern.Concat(legacy);
		if (!string.IsNullOrWhiteSpace(input.Search))
		{
			var term = input.Search.Trim().ToLowerInvariant();
			query = query.Where(x => x.Title.ToLower().Contains(term) || x.FileName.ToLower().Contains(term) ||
				x.ChapterName.ToLower().Contains(term) || (x.Topic != null && x.Topic.ToLower().Contains(term)));
		}
		var page = new MobilePage<MobileSubjectResourceDto> { StudentId = p.Student.Id, AcademicYearId = p.Year.Id,
			PageNumber = input.PageNumber, PageSize = input.PageSize, TotalCount = await AsyncExecuter.CountAsync(query) };
		var skip = (long)(input.PageNumber - 1) * input.PageSize;
		if (skip >= page.TotalCount) return page;
		var rows = await AsyncExecuter.ToListAsync(query.OrderBy(x => x.ChapterNumber).ThenBy(x => x.ChapterId)
			.ThenBy(x => x.Id).ThenBy(x => x.IsLegacy).Skip((int)skip).Take(input.PageSize));
		page.Items = rows.Select(x =>
		{
			var fileName = x.IsLegacy ? System.IO.Path.GetFileName(x.FileName) : x.FileName;
			return new MobileSubjectResourceDto(x.Id, subjectId, x.ChapterId, x.ChapterName, x.IsLegacy ? fileName : x.Title,
				x.Topic, x.ResourceType, fileName, x.ContentType ?? DocumentContentType(fileName), x.Size,
				ResourceDownloadRoute(p, x.ChapterId, x.Id), x.UploadedAt ?? (x.PublishedAt.HasValue ? new DateTimeOffset(x.PublishedAt.Value.ToUniversalTime()) : null))
				{ ChapterNumber = x.ChapterNumber };
		}).ToList();
		return page;
	}

	private static string ResourceDownloadRoute(MobilePlacement p, Guid chapterId, Guid resourceId) =>
		$"/api/mobile/v1/academics/syllabus/chapters/{chapterId}/resources/{resourceId}/download?studentId={p.Student.Id}&academicYearId={p.Year.Id}";
}
