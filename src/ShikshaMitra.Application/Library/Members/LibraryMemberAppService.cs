using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Common;
using ShikshaMitra.Constants.Permissions;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Library.Books;
using ShikshaMitra.Library.Charges;
using ShikshaMitra.Library.IssueReturn;
using ShikshaMitra.Library.Setting.GeneralSetting.BookCategory;
using ShikshaMitra.Library.Setting.ChargeCategory;
using ShikshaMitra.Library.Shared;
using ShikshaMitra.Students;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Guids;

namespace ShikshaMitra.Library.Members;

[Authorize(ShikshaMitraSubmodulePermissions.Library.LibraryMembers.View)]
[RemoteService(false)]
public partial class LibraryMemberAppService(
IRepository<LibraryMember, Guid> libraryMemberRepository,
IStudentRepository studentRepository,
IRepository<BookCopy, Guid> bookCopyRepository,
IRepository<Book, Guid> bookRepository,
IRepository<BookCategory, Guid> bookCategoryRepository,
IRepository<LibraryCharge, Guid> libraryChargeRepository,
IRepository<LibraryChargeCategory, Guid> libraryChargeCategoryRepository,
LibraryMemberManager libraryMemberManager,
IGuidGenerator guidGenerator,
ILibraryAccessService libraryAccess,
LibraryMemberStatisticsReader statisticsReader,
LibraryStoredLoanScope loanScope,
LibraryStoredReservationScope requestScope,
ILibraryChargePositionReader chargePositionReader
) : ApplicationService, ILibraryMemberAppService
{
  [Authorize(ShikshaMitraSubmodulePermissions.Library.LibraryMembers.Update)]
  public async Task CreateLibraryMember(Guid studentId, bool isActive = true)
  {
    var student = await GetStudentForLibraryMemberAsync(studentId);

    var memberIdentifier = libraryMemberManager.GetMemberIdentifier(student);

    var libraryMember = new LibraryMember(
    guidGenerator.Create(),
    CurrentTenant.Id,
    student.Id,
    memberIdentifier,
    isActive
    );

    await libraryMemberRepository.InsertAsync(libraryMember);
  }

  [Authorize(ShikshaMitraSubmodulePermissions.Library.LibraryMembers.Update)]
  public async Task HandleLibraryMemberAsync(Guid studentId, bool isActive = true)
  {
    await GetStudentForLibraryMemberAsync(studentId);

    var libraryMember = await libraryMemberRepository.FindAsync(x => x.StudentId == studentId);
    if (libraryMember != null)
    {
      libraryMember.ChangeMemberStatus(isActive);
      await libraryMemberRepository.UpdateAsync(libraryMember);
    }
    else
    {
      await CreateLibraryMember(studentId, isActive);
    }
  }

  private async Task<Student> GetStudentForLibraryMemberAsync(Guid studentId)
  {
    await libraryAccess.EnsureMemberAsync(studentId);
    var queryable = await studentRepository.GetQueryableWithoutAutoIncludesAsync();
    var student = await AsyncExecuter.FirstOrDefaultAsync(queryable.Where(student => student.Id == studentId));

    return student ?? throw new EntityNotFoundException($"Student with id: {studentId} not found");
  }

  public async Task<PaginatedResponse<LibraryMemberDto>> GetListAsync(GetLibraryMembersInput input)
  {
    var studentQueryable = await libraryAccess.GetStudentsAsync();
    var employeeQueryable = await libraryAccess.GetEmployeesAsync();

    // Base filters for search
    if (!string.IsNullOrWhiteSpace(input.Search))
    {
      var search = input.Search.Trim().ToLower();
      studentQueryable = studentQueryable.Where(x =>
      (x.FirstName != null && x.FirstName.ToLower().Contains(search)) ||
      (x.LastName != null && x.LastName.ToLower().Contains(search)) ||
      (x.ContactDetail != null && x.ContactDetail.PrimaryContactNo != null && x.ContactDetail.PrimaryContactNo.Contains(search))
      );

      employeeQueryable = employeeQueryable.Where(x =>
      (x.FirstName != null && x.FirstName.ToLower().Contains(search)) ||
      (x.LastName != null && x.LastName.ToLower().Contains(search)) ||
      (x.MobileNo != null && x.MobileNo.Contains(search))
      );
    }

    // Only active library members
    studentQueryable = studentQueryable.Where(s => s.AdditionalDetail != null && s.AdditionalDetail.IsLibraryMember == true);
    employeeQueryable = employeeQueryable.Where(e => e.AdditionalDetails != null && e.AdditionalDetails.LibraryMember == true);

    // Apply role filters to base queries
    var includeStudents = string.IsNullOrEmpty(input.Role) || input.Role.Equals("Student", StringComparison.OrdinalIgnoreCase);
    var includeTeachers = string.IsNullOrEmpty(input.Role) || input.Role.Equals("Teacher", StringComparison.OrdinalIgnoreCase);
    var includeStaff = string.IsNullOrEmpty(input.Role) || input.Role.Equals("Staff", StringComparison.OrdinalIgnoreCase);

    if (!includeStudents)
    {
      studentQueryable = studentQueryable.Where(x => false);
    }

    if (!includeTeachers && !includeStaff)
    {
      employeeQueryable = employeeQueryable.Where(x => false);
    }
    else if (includeTeachers && !includeStaff)
    {
      employeeQueryable = employeeQueryable.Where(x => x.EmployeeGroup == EmployeeGroupType.Teaching);
    }
    else if (!includeTeachers && includeStaff)
    {
      employeeQueryable = employeeQueryable.Where(x => x.EmployeeGroup == EmployeeGroupType.NonTeaching);
    }

    // Calculate total count
    var studentCount = includeStudents ? await AsyncExecuter.CountAsync(studentQueryable) : 0;
    var employeeCount = includeTeachers || includeStaff ? await AsyncExecuter.CountAsync(employeeQueryable) : 0;
    var totalCount = studentCount + employeeCount;
    var studentTake = Math.Min(input.MaxResultCount, Math.Max(0, studentCount - input.SkipCount));
    var employeeSkip = Math.Max(0, input.SkipCount - studentCount);
    var employeeTake = input.MaxResultCount - studentTake;
    List<LibraryMemberProfiles.StudentProfile> students = studentTake <= 0 ? [] : await AsyncExecuter.ToListAsync(
      LibraryMemberProfiles.SelectStudents(studentQueryable.OrderByDescending(x => x.CreationTime)
        .Skip(input.SkipCount).Take(studentTake)));
    List<LibraryMemberProfiles.EmployeeProfile> employees = employeeTake <= 0 || employeeSkip >= employeeCount
      ? []
      : await AsyncExecuter.ToListAsync(LibraryMemberProfiles.SelectEmployees(employeeQueryable
        .OrderByDescending(x => x.CreationTime).Skip(employeeSkip).Take(employeeTake)));

    var statistics = await GetStatisticsMapAsync(students.Select(x => x.Id).Concat(employees.Select(x => x.Id)));
    var items = new List<LibraryMemberDto>(students.Count + employees.Count);
    if (students.Count > 0)
    {
      var studentIds = students.Select(s => s.Id).ToArray();
      var libMembers = await AsyncExecuter.ToListAsync(
          (await libraryMemberRepository.GetQueryableAsync()).Where(lm => Enumerable.Contains(studentIds, lm.StudentId))
            .Select(lm => new { lm.StudentId, lm.MemberIdentifier })
      );
      var libMemberLookup = libMembers.ToDictionary(lm => lm.StudentId, lm => lm.MemberIdentifier);
      items.AddRange(students.Select(student =>
        student.ToDto(libMemberLookup.GetValueOrDefault(student.Id), statistics[student.Id], preferSecondaryPhone: true)));
    }

    items.AddRange(employees.Select(employee => employee.ToDto(statistics[employee.Id], directory: true)));

    var pageSize = input.MaxResultCount <= 0 ? 10 : input.MaxResultCount;
    var currentPage = (input.SkipCount / pageSize) + 1;

    return new PaginatedResponse<LibraryMemberDto>
    {
      TotalCount = totalCount,
      CurrentPage = currentPage,
      PageSize = pageSize,
      TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize),
      Items = items
    };
  }

  public async Task<PaginatedResponse<MemberBorrowedBookDto>> GetBorrowedBooksAsync(Guid memberId, int page = 1, int pageSize = 10)
  {
    page = Math.Max(page, 1);
    pageSize = Math.Clamp(pageSize, 1, 100);
    var filteredQuery = (await GetMemberLoanQueryAsync(memberId)).Where(i => i.Status == BookIssueStatus.Issued);

    var totalCount = await AsyncExecuter.CountAsync(filteredQuery);
    var totalPages = (int) Math.Ceiling(totalCount / (double) pageSize);

    var offset = ((long)page - 1) * pageSize;
    List<BookIssue> issues = offset >= totalCount ? [] : await AsyncExecuter.ToListAsync(
      filteredQuery.OrderByDescending(i => i.SchoolIssueDate).ThenByDescending(i => i.CreationTime).ThenBy(i => i.Id)
        .Skip((int)offset).Take(pageSize));

    var books = await GetMemberIssueBooksAsync(issues);

    var items = issues.Select(issue =>
    {
      var dto = new MemberBorrowedBookDto
      {
        Id = issue.Id,
        AccessionNo = issue.AccessionNumber,
        IssuedOn = issue.IssueDate,
        DueOn = issue.DueDate,
        AcademicYearId = issue.AcademicYearId,
        SchoolIssueDate = issue.SchoolIssueDate,
        SchoolDueDate = issue.SchoolDueDate,
        IssueDateProvenance = (int)issue.IssueDateProvenance,
        DueDateProvenance = (int)issue.DueDateProvenance
      };

      var book = books[issue.Id];
      dto.CopyId = book.CopyId; dto.BookId = book.BookId; dto.BookTitle = book.Title; dto.BookCategory = book.Category;
      dto.CopyLinkSource = book.LinkSource; dto.RequiresCopyReconciliation = book.RequiresReconciliation;

      return dto;
    }).ToList();

    return new PaginatedResponse<MemberBorrowedBookDto>
    {
      TotalCount = totalCount,
      CurrentPage = page,
      PageSize = pageSize,
      TotalPages = totalPages,
      Items = items
    };
  }

  public async Task<PaginatedResponse<MemberReservedBookDto>> GetReservedBooksAsync(Guid memberId, int page = 1, int pageSize = 10)
  {
    page = Math.Max(page, 1);
    pageSize = Math.Clamp(pageSize, 1, 100);
    var filteredQuery = await GetMemberRequestQueryAsync(memberId);

    var totalCount = await AsyncExecuter.CountAsync(filteredQuery);
    var result = new PaginatedResponse<MemberReservedBookDto>
    {
      TotalCount = totalCount,
      CurrentPage = page,
      PageSize = pageSize,
      TotalPages = (int)Math.Ceiling(totalCount / (double)pageSize)
    };
    var offset = ((long)page - 1) * pageSize;
    if (offset >= totalCount) return result;

    var reservations = await AsyncExecuter.ToListAsync(
      filteredQuery.OrderByDescending(r => r.SchoolRequestedDate).ThenByDescending(r => r.CreationTime).ThenBy(r => r.Id)
        .Skip((int)offset).Take(pageSize));
    if (reservations.Count == 0) return result;

    var bookIds = reservations.Select(r => r.BookId).Distinct().ToArray();
    var books = await bookRepository.GetQueryableAsync();
    var categories = await bookCategoryRepository.GetQueryableAsync();
    var bookLookup = (await AsyncExecuter.ToListAsync(
      from book in books
      where book.TenantId == CurrentTenant.Id && Enumerable.Contains(bookIds, book.Id)
      join category in categories on book.CategoryId equals category.Id into categoryMatches
      from category in categoryMatches.DefaultIfEmpty()
      select new { book.Id, book.Title, book.Author, Category = category == null ? null : category.Name }))
      .ToDictionary(book => book.Id);

    result.Items = reservations.Select(reservation =>
    {
      var dto = new MemberReservedBookDto
      {
        Id = reservation.Id,
        ReservedOn = reservation.RequestedDate,
        AcademicYearId = reservation.AcademicYearId,
        RequestedDate = reservation.SchoolRequestedDate,
        RequestExpiryDate = reservation.SchoolRequestExpiryDate,
        RequestedDateProvenance = (int)reservation.RequestedDateProvenance,
        RequestExpiryDateProvenance = (int)reservation.RequestExpiryDateProvenance,
        State = (int)reservation.State
      };

      if (bookLookup.TryGetValue(reservation.BookId, out var book))
      {
        dto.BookTitle = book.Title;
        dto.Author = book.Author;
        dto.BookCategory = book.Category;
      }

      return dto;
    }).ToList();

    return result;
  }

  public async Task<PaginatedResponse<MemberBorrowHistoryDto>> GetBorrowHistoryAsync(Guid memberId, int page = 1, int pageSize = 10)
  {
    page = Math.Max(page, 1);
    pageSize = Math.Clamp(pageSize, 1, 100);
    var filteredQuery = await GetMemberLoanQueryAsync(memberId);

    var totalCount = await AsyncExecuter.CountAsync(filteredQuery);
    var totalPages = (int) Math.Ceiling(totalCount / (double) pageSize);

    var offset = ((long)page - 1) * pageSize;
    List<BookIssue> issues = offset >= totalCount ? [] : await AsyncExecuter.ToListAsync(
      filteredQuery.OrderByDescending(i => i.SchoolIssueDate).ThenByDescending(i => i.CreationTime).ThenBy(i => i.Id)
        .Skip((int)offset).Take(pageSize));

    var books = await GetMemberIssueBooksAsync(issues);

    var items = issues.Select(issue =>
    {
      var dto = new MemberBorrowHistoryDto
      {
        BorrowId = issue.Id,
        BookId = books[issue.Id].BookId ?? Guid.Empty,
        AccessionNo = issue.AccessionNumber,
        IssuedOn = issue.IssueDate,
        DueOn = issue.DueDate,
        AcademicYearId = issue.AcademicYearId,
        SchoolIssueDate = issue.SchoolIssueDate,
        SchoolDueDate = issue.SchoolDueDate,
        SchoolReturnDate = issue.SchoolReturnDate,
        IssueDateProvenance = (int)issue.IssueDateProvenance,
        DueDateProvenance = (int)issue.DueDateProvenance,
        ReturnDateProvenance = (int)issue.ReturnDateProvenance,
        ReturnedOn = issue.ReturnDate,
        StoredStatus = (int)issue.Status
      };

      var book = books[issue.Id];
      dto.CopyId = book.CopyId; dto.BookTitle = book.Title; dto.BookCategory = book.Category;
      dto.CopyLinkSource = book.LinkSource; dto.RequiresCopyReconciliation = book.RequiresReconciliation;

      return dto;
    }).ToList();

    return new PaginatedResponse<MemberBorrowHistoryDto>
    {
      TotalCount = totalCount,
      CurrentPage = page,
      PageSize = pageSize,
      TotalPages = totalPages,
      Items = items
    };
  }
}
