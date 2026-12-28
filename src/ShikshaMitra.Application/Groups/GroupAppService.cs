using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Communication;
using ShikshaMitra.Common;
using ShikshaMitra.Groups;
using ShikshaMitra.HR.Employees;
using ShikshaMitra.Students;
using ShikshaMitra.TenantSettings.Divisions;
using ShikshaMitra.TenantSettings.EducationBoards;
using ShikshaMitra.TenantSettings.EducationMediums;
using ShikshaMitra.TenantSettings.Standards;
using Volo.Abp;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace ShikshaMitra.Application.Groups;

/// <summary>
/// Application service for Group management including CRUD and member resolution
/// </summary>
[RemoteService(false)]

public partial class GroupAppService : ApplicationService, IGroupAppService
{
    private readonly IRepository<Group, Guid> _repository;
    private readonly Lazy<IGroupRepository> _groupRepository;
    private readonly Lazy<IRepository<Student, Guid>> _studentRepository;
    private readonly IEmployeeRepository _employeeRepository;
    private readonly Lazy<IRepository<IdentityRole, Guid>> _roleRepository;
    private readonly Lazy<IRepository<Standard, Guid>> _standardRepository;
    private readonly Lazy<IRepository<Division, Guid>> _divisionRepository;
    private readonly Lazy<IRepository<EducationMediumStage, Guid>> _stageRepository;
    private readonly Lazy<IRepository<EducationMedium, Guid>> _mediumRepository;
    private readonly Lazy<IRepository<EducationBoard, Guid>> _boardRepository;
    private readonly Lazy<StudentAudienceRules> _studentAudienceRules;
    private readonly Lazy<EmployeeAudienceRules> _employeeAudienceRules;

    public GroupAppService(
        IRepository<Group, Guid> repository,
        Lazy<IGroupRepository> groupRepository,
        Lazy<IRepository<Student, Guid>> studentRepository,
        IEmployeeRepository employeeRepository,
        Lazy<IRepository<IdentityRole, Guid>> roleRepository,
        Lazy<IRepository<Standard, Guid>> standardRepository,
        Lazy<IRepository<Division, Guid>> divisionRepository,
        Lazy<IRepository<EducationMediumStage, Guid>> stageRepository,
        Lazy<IRepository<EducationMedium, Guid>> mediumRepository,
        Lazy<IRepository<EducationBoard, Guid>> boardRepository,
        Lazy<StudentAudienceRules> studentAudienceRules,
        Lazy<EmployeeAudienceRules> employeeAudienceRules)
    {
        _repository = repository;
        _groupRepository = groupRepository;
        _studentRepository = studentRepository;
        _employeeRepository = employeeRepository;
        _roleRepository = roleRepository;
        _standardRepository = standardRepository;
        _divisionRepository = divisionRepository;
        _stageRepository = stageRepository;
        _mediumRepository = mediumRepository;
        _boardRepository = boardRepository;
        _studentAudienceRules = studentAudienceRules;
        _employeeAudienceRules = employeeAudienceRules;
    }

    #region CRUD Operations

    private GroupAudienceReferences AudienceReferences =>
        LazyServiceProvider.LazyGetRequiredService<GroupAudienceReferences>();

    public async Task<GroupDto> GetAsync(Guid id)
    {
        var group = await _groupRepository.Value.GetWithDetailsAsync(id);
        if (group == null)
            throw new UserFriendlyException($"Group with ID {id} not found.");

        var dto = await MapToDtoAsync(group);
        dto.CanDelete = !(await AudienceReferences.FindUsedAsync(group.TenantId, group.AcademicYearId, [id])).Contains(id);
        return dto;
    }

    public async Task<PagedResultDto<GroupDto>> GetListAsync(GetGroupListRequestDto input)
    {
        var academicScope = new AcademicAudienceFilter
        {
            BoardId = input.BoardId,
            MediumId = input.MediumId,
            ClassId = input.ClassId,
            DivisionId = input.DivisionId,
        };
        var audienceGroupIds = academicScope.IsActive
            ? (await LazyServiceProvider.LazyGetRequiredService<AcademicAudienceScopeReader>()
                .LoadAsync(input.AcademicYearId, academicScope)).GroupIds.ToArray()
            : null;
        if (audienceGroupIds is { Length: 0 })
            return new PagedResultDto<GroupDto>(0, []);

        var filters = CommunicationColumnFilter.Read(input.ColumnFilters,
            "name", "description", "studentCount", "employeeCount", "memberCount");
        if (filters.Length > 0)
        {
            var result = await GetFilteredListAsync(input, audienceGroupIds, filters);
            await SetDeleteAvailabilityAsync(input.AcademicYearId, result.Items);
            return result;
        }

        var totalCount = await _groupRepository.Value.GetCountAsync(
            input.AcademicYearId,
            input.Filter,
            audienceGroupIds: audienceGroupIds);

        if (!input.IncludeDetails)
        {
            var lightweightDtos = new List<GroupDto>();
            var groupsWithCounts = await _groupRepository.Value.GetListWithDetailsAsync(
                input.AcademicYearId,
                input.Filter,
                input.SkipCount,
                input.MaxResultCount,
                audienceGroupIds: audienceGroupIds);

            foreach (var group in groupsWithCounts)
            {
                var countDto = await MapToDtoAsync(group);

                lightweightDtos.Add(ToGroupListSummary(group, countDto));
            }

            await SetDeleteAvailabilityAsync(input.AcademicYearId, lightweightDtos);
            return new PagedResultDto<GroupDto>(totalCount, lightweightDtos);
        }

        var groups = await _groupRepository.Value.GetListWithDetailsAsync(
            input.AcademicYearId,
            input.Filter,
            input.SkipCount,
            input.MaxResultCount,
            audienceGroupIds: audienceGroupIds);

        var dtos = new List<GroupDto>();
        foreach (var group in groups)
        {
            var dto = await MapToDtoAsync(group);
            dtos.Add(dto);
        }

        await SetDeleteAvailabilityAsync(input.AcademicYearId, dtos);
        return new PagedResultDto<GroupDto>(totalCount, dtos);
    }

    private async Task SetDeleteAvailabilityAsync(Guid academicYearId, IReadOnlyList<GroupDto> groups)
    {
        var used = await AudienceReferences.FindUsedAsync(CurrentTenant.Id, academicYearId, groups.Select(group => group.Id).ToArray());
        foreach (var group in groups)
            group.CanDelete = !used.Contains(group.Id);
    }

    private static GroupDto ToGroupListSummary(Group group, GroupDto counts) => new()
    {
        Id = group.Id,
        TenantId = group.TenantId ?? Guid.Empty,
        AcademicYearId = group.AcademicYearId,
        Name = group.Name,
        Description = group.Description,
        MemberCount = counts.MemberCount,
        StudentCount = counts.StudentCount,
        EmployeeCount = counts.EmployeeCount,
        CreationTime = group.CreationTime,
        CreatorId = group.CreatorId,
        LastModificationTime = group.LastModificationTime,
        LastModifierId = group.LastModifierId,
    };

    private async Task<PagedResultDto<GroupDto>> GetFilteredListAsync(
        GetGroupListRequestDto input, Guid[]? audienceGroupIds, CommunicationColumnFilter[][] filters)
    {
        var groups = await _groupRepository.Value.GetListWithDetailsAsync(input.AcademicYearId, input.Filter,
            audienceGroupIds: audienceGroupIds);
        var textFilters = filters.Where(group => group[0].Column is "name" or "description").ToArray();
        var countFilters = filters.Except(textFilters).ToArray();
        var candidates = groups.Where(group => textFilters.All(criteria => criteria.Any(filter =>
            filter.Text(filter.Column == "name" ? group.Name :
                AnnouncementFormatRenderer.PlainMessage(group.Description ?? string.Empty))))).ToList();
        var items = new List<GroupDto>();
        if (countFilters.Length == 0)
        {
            foreach (var group in candidates.Skip(input.SkipCount).Take(input.MaxResultCount))
            {
                var dto = await MapToDtoAsync(group);
                items.Add(input.IncludeDetails ? dto : ToGroupListSummary(group, dto));
            }
            return new PagedResultDto<GroupDto>(candidates.Count, items);
        }

        var total = 0;
        foreach (var group in candidates)
        {
            var dto = await MapToDtoAsync(group);
            if (!countFilters.All(criteria => criteria.Any(filter => filter.Number(filter.Column switch
            {
                "studentCount" => dto.StudentCount,
                "employeeCount" => dto.EmployeeCount,
                _ => dto.MemberCount
            })))) continue;
            if (total >= input.SkipCount && items.Count < input.MaxResultCount)
                items.Add(input.IncludeDetails ? dto : ToGroupListSummary(group, dto));
            total++;
        }
        return new PagedResultDto<GroupDto>(total, items);
    }

    public async Task ValidateDetailsAsync(Guid academicYearId, Guid? groupId, GroupDetailsDto input)
    {
        CheckAcademicYear(academicYearId);
        if (groupId.HasValue)
        {
            var group = await _repository.FindAsync(groupId.Value);
            if (group == null || group.AcademicYearId != academicYearId)
                throw new EntityNotFoundException(typeof(Group), groupId.Value);
        }

        await CheckNameAvailabilityAsync(academicYearId, input.Name, groupId);
    }

    public async Task<GroupAudiencePreviewDto> PreviewAudienceAsync(Guid academicYearId, GroupAudienceDto input)
    {
        CheckAcademicYear(academicYearId);
        await ValidateConfiguredRulesAsync(input);

        var group = Group.Create(GuidGenerator.Create(), CurrentTenant.Id, academicYearId, "Audience preview", null);
        await ApplyAudienceAsync(group, input);
        var studentIds = await ResolveStudentMemberIdsAsync(group);
        var employeeIds = await ResolveEmployeeMemberIdsAsync(group);
        var includedStudents = studentIds.ToHashSet();
        var includedEmployees = employeeIds.ToHashSet();
        var directCount = group.Members.Count(member => member.MemberType == GroupMemberType.Student
            ? includedStudents.Contains(member.MemberId)
            : includedEmployees.Contains(member.MemberId));
        return new GroupAudiencePreviewDto(studentIds.Count, employeeIds.Count, directCount);
    }

    public async Task<GroupDto> CreateAsync(Guid academicYearId, CreateUpdateGroupDto input)
    {
        CheckAcademicYear(academicYearId);
        await ValidateConfiguredRulesAsync(input);
        await CheckNameAvailabilityAsync(academicYearId, input.Name);

        var group = Group.Create(GuidGenerator.Create(), CurrentTenant.Id, academicYearId, input.Name, input.Description);
        await ApplyAudienceAsync(group, input);
        await _repository.InsertAsync(group, autoSave: true);
        return await GetAsync(group.Id);
    }

    public async Task<GroupDto> UpdateAsync(Guid id, Guid academicYearId, CreateUpdateGroupDto input)
    {
        var group = await _groupRepository.Value.GetWithDetailsAsync(id);
        if (group == null || (academicYearId != Guid.Empty && group.AcademicYearId != academicYearId))
            throw new EntityNotFoundException(typeof(Group), id);

        await ValidateConfiguredRulesAsync(input);
        await CheckNameAvailabilityAsync(group.AcademicYearId, input.Name, id);

        group.Update(input.Name, input.Description);
        await ApplyAudienceAsync(group, input);
        await _repository.UpdateAsync(group, autoSave: true);
        return await GetAsync(id);
    }

    private static void CheckAcademicYear(Guid academicYearId)
    {
        if (academicYearId == Guid.Empty)
            throw new AbpValidationException("An academic year is required.");
    }

    private async Task CheckNameAvailabilityAsync(Guid academicYearId, string name, Guid? groupId = null)
    {
        if (await _groupRepository.Value.ExistsByNameAsync(academicYearId, name, groupId))
            throw new UserFriendlyException($"A group with name '{name}' already exists.");
    }

    private async Task ApplyAudienceAsync(Group group, GroupAudienceDto input)
    {
        group.SetAudienceExclusions(input.ExcludedStudentIds, input.ExcludedEmployeeIds);
        group.UpdateRuleBasedSelection(input.RuleBased?.DivisionIds ?? [], input.RuleBased?.RoleIds ?? []);
        group.UpdateNameBasedSelection(input.NameBased?.DivisionIds ?? [], input.NameBased?.RoleIds ?? []);
        ApplyRules(group, GroupSelectionType.RuleBased, input.RuleBased);
        ApplyRules(group, GroupSelectionType.NameBased, input.NameBased);

        group.ClearMembers();
        var members = GetDistinctMembers(input.NameBased?.SelectedMembers ?? []).ToList();
        var studentIds = members.Where(member => member.MemberType == GroupMemberType.Student)
            .Select(member => member.MemberId).ToArray();
        var employeeIds = members.Where(member => member.MemberType == GroupMemberType.Employee)
            .Select(member => member.MemberId).ToArray();

        if (studentIds.Length > 0)
        {
            var students = (await _studentRepository.Value.GetQueryableAsync()).Where(student =>
                student.AcademicYearId == group.AcademicYearId && Enumerable.Contains(studentIds, student.Id));
            if (await AsyncExecuter.CountAsync(students) != studentIds.Length)
                throw new AbpValidationException("Selected students must belong to the group's academic year.");
        }

        var employees = new Dictionary<Guid, Guid?>();
        if (employeeIds.Length > 0)
        {
            var activeEmployees = (await _employeeRepository.GetQueryableAsync()).Where(IsActiveEmployeeExpression());
            employees = (await AsyncExecuter.ToListAsync(activeEmployees
                .Where(employee => Enumerable.Contains(employeeIds, employee.Id))
                .Select(employee => new { employee.Id, employee.UserId })))
                .ToDictionary(employee => employee.Id, employee => employee.UserId);
            if (employees.Count != employeeIds.Length)
                throw new UserFriendlyException("Only active employees can be added to calendar groups.");
        }

        foreach (var member in members)
        {
            var userId = member.MemberType == GroupMemberType.Employee
                ? employees[member.MemberId]
                : member.UserId;
            group.AddMember(new GroupMember(GuidGenerator.Create(), group.Id, member.MemberType, member.MemberId, userId));
        }
    }

    private void ApplyRules(Group group, GroupSelectionType type, RuleBasedSelectionDto? selection)
    {
        group.ClearStudentRules(type);
        group.ClearEmployeeRules(type);
        if (selection == null)
            return;

        foreach (var (rule, position) in selection.StudentFilters.Select((rule, position) => (rule, position)))
            group.AddStudentRule(new GroupStudentRule(GuidGenerator.Create(), group.Id, type, rule.Field, rule.Operator,
                rule.Value, position == 0 ? RuleConjunction.And : rule.Conjunction, position));

        foreach (var (rule, position) in selection.EmployeeFilters.Select((rule, position) => (rule, position)))
            group.AddEmployeeRule(new GroupEmployeeRule(GuidGenerator.Create(), group.Id, type, rule.Field, rule.Operator,
                rule.Value, position == 0 ? RuleConjunction.And : rule.Conjunction, position));
    }

    [UnitOfWork(true)]
    public async Task DeleteAsync(Guid id)
    {
        await AudienceReferences.LockAsync(CurrentTenant.Id);
        var group = await _repository.FindAsync(id);
        if (group is null) return;

        var used = await AudienceReferences.FindUsedAsync(group.TenantId, group.AcademicYearId, [id]);
        if (used.Contains(id))
            throw new UserFriendlyException("This group is used by a communication record and cannot be deleted.", code: "Group:InUse");

        await _repository.DeleteAsync(group);
    }

    #endregion

    #region User Selection for Name-Based Groups

    public async Task<PagedResultDto<UserSelectionDto>> GetUsersForSelectionAsync(GetUsersForSelectionDto input)
    {
        await CheckRuleAccessAsync(input.StudentFilters.Select(rule => (StudentRuleField)rule.Field),
            input.EmployeeFilters.Select(rule => (EmployeeRuleField)rule.Field));
        var studentResults = await GetStudentsForSelectionAsync(input);
        var employeeResults = await GetEmployeesForSelectionAsync(input);

        var combinedItems = studentResults.Items
            .Concat(employeeResults.Items)
            .OrderBy(u => u.DisplayName)
            .ToList();

        var totalCount = studentResults.TotalCount + employeeResults.TotalCount;

        var pagedItems = combinedItems
            .Skip(input.SkipCount)
            .Take(input.MaxResultCount)
            .ToList();

        return new PagedResultDto<UserSelectionDto>(totalCount, pagedItems);
    }

    private async Task<PagedResultDto<UserSelectionDto>> GetStudentsForSelectionAsync(GetUsersForSelectionDto input)
    {
        var query = await _studentRepository.Value.GetQueryableAsync();

        // Filter by academic year
        query = query.Where(s => s.AcademicYearId == input.AcademicYearId);

        // Apply division filters
        if (input.DivisionFilters.Count > 0)
        {
            query = query.Where(s =>
                s.DivisionId.HasValue && input.DivisionFilters.Contains(s.DivisionId.Value));
        }

        // Apply search term
        if (!string.IsNullOrWhiteSpace(input.SearchTerm))
        {
            var searchLower = input.SearchTerm.ToLower();
            query = query.Where(s =>
                (s.FirstName != null && s.FirstName.ToLower().Contains(searchLower)) ||
                (s.LastName != null && s.LastName.ToLower().Contains(searchLower)) ||
                (s.MiddleName != null && s.MiddleName.ToLower().Contains(searchLower)) ||
                (s.RollNo.HasValue && s.RollNo.ToString()!.Contains(searchLower)) ||
                (s.GrNo.HasValue && s.GrNo.ToString()!.Contains(searchLower)));
        }

        // Apply additional filters using RuleQueryBuilder
        if (input.StudentFilters.Count > 0)
        {
            var studentRules = input.StudentFilters.Select(f => new StudentRuleDto
            {
                Field = (StudentRuleField) f.Field,
                Operator = f.Operator,
                Conjunction = f.Conjunction,
                Value = f.Value
            }).ToList();

            foreach (var rule in studentRules)
            {
                ValidateConjunction(rule.Conjunction);
                ValidateStudentRule(rule.Field, rule.Operator, rule.Value);
            }
            query = await _studentAudienceRules.Value.ApplyAsync(query, input.AcademicYearId, studentRules);
        }

        var totalCount = await AsyncExecuter.CountAsync(query);

        var candidateLimit = GetSelectionCandidateLimit(input);
        var students = await AsyncExecuter.ToListAsync(
            query
                .OrderBy(s => s.FirstName)
                .ThenBy(s => s.LastName)
                .Take(candidateLimit));

        // Get standard and division names
        var standardIds = students.Where(s => s.StandardId.HasValue).Select(s => s.StandardId!.Value).Distinct().ToList();
        var divisionIds = students.Where(s => s.DivisionId.HasValue).Select(s => s.DivisionId!.Value).Distinct().ToList();

        var standards = await AsyncExecuter.ToListAsync(
            (await _standardRepository.Value.GetQueryableAsync()).Where(s => standardIds.Contains(s.Id)));
        var divisions = await AsyncExecuter.ToListAsync(
            (await _divisionRepository.Value.GetQueryableAsync()).Where(d => divisionIds.Contains(d.Id)));

        var items = students.Select(s => new UserSelectionDto
        {
            MemberType = GroupMemberType.Student,
            MemberId = s.Id,
            UserId = null, // Students may not have UserId linked yet
            DisplayName = string.Join(" ", new[] { s.FirstName, s.MiddleName, s.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))),
            Identifier = s.RollNo?.ToString() ?? s.GrNo?.ToString(),
            StandardName = s.StandardId.HasValue ? standards.FirstOrDefault(st => st.Id == s.StandardId)?.Name : null,
            DivisionName = s.DivisionId.HasValue ? divisions.FirstOrDefault(d => d.Id == s.DivisionId)?.Name : null
        }).ToList();

        return new PagedResultDto<UserSelectionDto>(totalCount, items);
    }

    private async Task<PagedResultDto<UserSelectionDto>> GetEmployeesForSelectionAsync(GetUsersForSelectionDto input)
    {
        var query = await _employeeRepository.GetQueryableAsync();

        query = query.Where(IsActiveEmployeeExpression());

        // Apply role filters
        if (input.RoleFilters.Count > 0)
        {
            query = query.Where(e => input.RoleFilters.Contains(e.RoleId));
        }

        // Apply search term
        if (!string.IsNullOrWhiteSpace(input.SearchTerm))
        {
            var searchLower = input.SearchTerm.ToLower();
            query = query.Where(e =>
                (e.FirstName != null && e.FirstName.ToLower().Contains(searchLower)) ||
                (e.LastName != null && e.LastName.ToLower().Contains(searchLower)) ||
                (e.MiddleName != null && e.MiddleName.ToLower().Contains(searchLower)) ||
                e.EmployeeCode.ToLower().Contains(searchLower) ||
                (e.Department != null && e.Department.ToLower().Contains(searchLower)) ||
                (e.Designation != null && e.Designation.ToLower().Contains(searchLower)) ||
                (e.MobileNo != null && e.MobileNo.ToLower().Contains(searchLower)) ||
                (e.Email != null && e.Email.ToLower().Contains(searchLower)));
        }

        // Apply additional filters using RuleQueryBuilder
        if (input.EmployeeFilters.Count > 0)
        {
            var employeeRules = input.EmployeeFilters.Select(f => new EmployeeRuleDto
            {
                Field = (EmployeeRuleField) f.Field,
                Operator = f.Operator,
                Conjunction = f.Conjunction,
                Value = f.Value
            }).ToList();

            foreach (var rule in employeeRules)
            {
                ValidateConjunction(rule.Conjunction);
                ValidateEmployeeRule(rule.Field, rule.Operator, rule.Value);
            }
            query = await _employeeAudienceRules.Value.ApplyAsync(query, employeeRules, MapEmployeeRuleField);
        }

        var totalCount = await AsyncExecuter.CountAsync(query);

        var candidateLimit = GetSelectionCandidateLimit(input);
        var employees = await AsyncExecuter.ToListAsync(
            query
                .OrderBy(e => e.FirstName)
                .ThenBy(e => e.LastName)
                .Take(candidateLimit));

        // Get role names separately
        var roleIds = employees.Select(e => e.RoleId).Distinct().ToList();
        var roles = await AsyncExecuter.ToListAsync(
            (await _roleRepository.Value.GetQueryableAsync()).Where(r => roleIds.Contains(r.Id)));

        var items = employees.Select(e => new UserSelectionDto
        {
            MemberType = GroupMemberType.Employee,
            MemberId = e.Id,
            UserId = e.UserId,
            DisplayName = e.EmployeeName,
            Identifier = e.EmployeeCode,
            EmployeeCode = e.EmployeeCode,
            Department = e.Department,
            Designation = e.Designation,
            RoleName = roles.FirstOrDefault(r => r.Id == e.RoleId)?.Name,
            MobileNo = e.MobileNo,
            Email = e.Email,
            EmployeeStatusType = e.EmployeeStatusType
        }).ToList();

        return new PagedResultDto<UserSelectionDto>(totalCount, items);
    }

    #endregion

    #region Member Resolution

    public async Task<List<Guid>> GetGroupMembersAsync(Guid groupId)
    {
        var group = await _groupRepository.Value.GetWithDetailsAsync(groupId);
        if (group == null)
            throw new UserFriendlyException($"Group with ID {groupId} not found.");

        return await ResolveGroupMembersAsync(group);
    }

    public async Task<GroupAudienceMembers> GetGroupAudienceAsync(Guid groupId)
    {
        var group = await _groupRepository.Value.GetWithDetailsAsync(groupId)
            ?? throw new UserFriendlyException($"Group with ID {groupId} not found.");
        await CheckRuleAccessAsync(group.GetRuleBasedStudentRules().Select(rule => rule.Field),
            group.GetRuleBasedEmployeeRules().Select(rule => rule.Field));

        return await ResolveAnnouncementGroupAudienceAsync(group);
    }

    internal async Task<GroupAudienceMembers> ResolveAnnouncementGroupAudienceAsync(Group group) =>
        new(await ResolveStudentMemberIdsAsync(group), await ResolveEmployeeMembersAsync(group));

    public async Task<bool> IsUserInGroupsAsync(Guid userId, List<Guid> groupIds)
    {
        foreach (var groupId in groupIds)
        {
            var members = await GetGroupMembersAsync(groupId);
            if (members.Contains(userId))
                return true;
        }

        return false;
    }

    public async Task<int> GetGroupMemberCountAsync(Guid groupId)
    {
        var group = await _groupRepository.Value.GetWithDetailsAsync(groupId);
        if (group == null)
            return 0;

        return await GetGroupMemberCountInternalAsync(group);
    }

    public async Task<List<Guid>> GetUserGroupIdsAsync(Guid userId, Guid? academicYearId = null)
    {
        var query = await _repository.WithDetailsAsync(group => group.EmployeeRules);
        if (academicYearId.HasValue)
        {
            query = query.Where(group => group.AcademicYearId == academicYearId.Value);
        }

        var groups = await AsyncExecuter.ToListAsync(query);
        if (groups.Count == 0) return [];

        // A stale member.UserId or two profiles linked to one login cannot confer staff access.
        var linkedId = CurrentTenant.Id is Guid tenantId
            ? await _employeeRepository.FindUniqueEmployeeIdForTenantUserAsync(tenantId, userId)
            : null;
        var employees = (await _employeeRepository.GetQueryableAsync())
            .Where(e => e.Id == linkedId && e.UserId == userId && e.EmployeeStatusType == EmployeeStatusType.Active);
        var staff = await AsyncExecuter.ToListAsync(employees.Select(e => new { e.Id, e.RoleId }));
        var staffIds = staff.Select(e => e.Id).ToArray();
        var manual = await AsyncExecuter.ToListAsync(query.SelectMany(g => g.Members)
            .Where(m => (m.MemberType == GroupMemberType.Student && m.UserId == userId) ||
                        (m.MemberType == GroupMemberType.Employee && Enumerable.Contains(staffIds, m.MemberId)))
            .Select(m => new { m.GroupId, m.MemberType, m.MemberId }));
        var byGroup = manual.ToLookup(m => m.GroupId);
        var result = new HashSet<Guid>();
        var dynamicGroups = new List<Group>();
        foreach (var group in groups)
        {
            var excludedEmployees = group.GetExcludedEmployeeIds();
            var excludedStudents = group.GetExcludedStudentIds();
            if (byGroup[group.Id].Any(m => m.MemberType == GroupMemberType.Student
                    ? !excludedStudents.Contains(m.MemberId) : !excludedEmployees.Contains(m.MemberId)))
            {
                result.Add(group.Id);
                continue;
            }
            if (staff.Count == 0) continue;
            if (group.GetRuleBasedEmployeeRules().Any())
                dynamicGroups.Add(group);
            else if (staff.Any(e => !excludedEmployees.Contains(e.Id) && group.RuleBasedRoleIds.Contains(e.RoleId)))
                result.Add(group.Id);
        }

        // Bound the SQL expression size while sharing the same rule and visibility predicates as delivery.
        foreach (var batch in dynamicGroups.Chunk(20))
        {
            IQueryable<Guid>? matches = null;
            foreach (var group in batch)
            {
                var groupId = group.Id;
                var eligible = await ApplyEmployeeGroupRulesAsync(employees, group);
                var ids = eligible.Select(_ => groupId);
                matches = matches == null ? ids : matches.Concat(ids);
            }
            result.UnionWith(await AsyncExecuter.ToListAsync(matches!));
        }
        return result.ToList();
    }

    private async Task<int> GetGroupMemberCountInternalAsync(Group group)
    {
        var employeeIds = await ResolveEmployeeMemberIdsAsync(group);
        var studentIds = await ResolveStudentMemberIdsAsync(group);
        return employeeIds.Count + studentIds.Count;
    }

    private async Task<List<Guid>> ResolveGroupMembersAsync(Group group)
    {
        var userIds = new HashSet<Guid>();

        // Get students matching academic selections and student rules
        var studentUserIds = await ResolveStudentMembersAsync(group);
        foreach (var id in studentUserIds)
            userIds.Add(id);

        // Get employees matching role selections and employee rules
        var employeeUserIds = await ResolveEmployeeMembersAsync(group);
        foreach (var id in employeeUserIds)
            userIds.Add(id);

        return userIds.ToList();
    }

    private async Task<List<Guid>> ResolveStudentMembersAsync(Group group)
    {
        var studentIds = await ResolveStudentMemberIdsAsync(group);
        if (studentIds.Count == 0)
            return new List<Guid>();

        var included = studentIds.ToHashSet();
        var memberUserIds = group.Members
            .Where(member => member.MemberType == GroupMemberType.Student && member.UserId.HasValue &&
                included.Contains(member.MemberId))
            .Select(member => member.UserId!.Value);

        return memberUserIds.Distinct().ToList();
    }

    private async Task<List<Guid>> ResolveStudentMemberIdsAsync(Group group)
    {
        var excluded = group.GetExcludedStudentIds();
        var ruleBasedStudentRules = group.GetRuleBasedStudentRules().ToList();
        var studentIds = new HashSet<Guid>(group.Members
            .Where(member => member.MemberType == GroupMemberType.Student && !excluded.Contains(member.MemberId))
            .Select(member => member.MemberId));

        // If no rule-based division selections and no student rules, skip students
        if (group.RuleBasedDivisionIds.Count == 0 && ruleBasedStudentRules.Count == 0)
            return studentIds.ToList();

        var query = await _studentRepository.Value.GetQueryableAsync();

        // Filter by academic year
        query = query.Where(s => s.AcademicYearId == group.AcademicYearId);
        if (excluded.Length > 0)
            query = query.Where(student => !Enumerable.Contains(excluded, student.Id));

        // Apply division selections from rule-based configuration
        if (group.RuleBasedDivisionIds.Count > 0)
        {
            query = query.Where(s =>
                s.DivisionId.HasValue && group.RuleBasedDivisionIds.Contains(s.DivisionId.Value));
        }

        // Apply student rules from rule-based configuration
        if (ruleBasedStudentRules.Count > 0)
        {
            var rules = ruleBasedStudentRules.Select(r => new StudentRuleDto
            {
                Field = r.Field,
                Operator = r.Operator,
                Conjunction = r.Conjunction,
                Value = r.Value
            }).ToList();

            query = await _studentAudienceRules.Value.ApplyAsync(query, group.AcademicYearId, rules);
        }

        studentIds.UnionWith(await AsyncExecuter.ToListAsync(query.Select(student => student.Id)));

        return studentIds.ToList();
    }

    private async Task<List<Guid>> ResolveEmployeeMembersAsync(Group group)
    {
        var employeeIds = await ResolveEmployeeMemberIdsAsync(group);
        if (employeeIds.Count == 0)
            return new List<Guid>();

        var query = await _employeeRepository.GetQueryableAsync();
        var employees = await AsyncExecuter.ToListAsync(query.Where(e => employeeIds.Contains(e.Id) && e.UserId.HasValue));

        return employees
            .Where(e => e.UserId.HasValue)
            .Select(e => e.UserId!.Value)
            .Distinct()
            .ToList();
    }

    private async Task<List<Guid>> ResolveEmployeeMemberIdsAsync(Group group)
    {
        var excluded = group.GetExcludedEmployeeIds();
        var ruleBasedEmployeeRules = group.GetRuleBasedEmployeeRules().ToList();
        var manualEmployeeIds = group.Members
            .Where(member => member.MemberType == GroupMemberType.Employee && !excluded.Contains(member.MemberId))
            .Select(member => member.MemberId)
            .Distinct()
            .ToList();

        var employeeIds = new HashSet<Guid>();

        var query = await _employeeRepository.GetQueryableAsync();
        query = query.Where(IsActiveEmployeeExpression());

        if (manualEmployeeIds.Count > 0)
        {
            var activeManualEmployees = await AsyncExecuter.ToListAsync(
                query.Where(e => manualEmployeeIds.Contains(e.Id)));
            foreach (var employee in activeManualEmployees)
            {
                employeeIds.Add(employee.Id);
            }
        }

        if (group.RuleBasedRoleIds.Count == 0 && ruleBasedEmployeeRules.Count == 0)
            return employeeIds.ToList();

        var ruleQuery = await ApplyEmployeeGroupRulesAsync(query, group);
        employeeIds.UnionWith(await AsyncExecuter.ToListAsync(ruleQuery.Select(employee => employee.Id)));
        return employeeIds.ToList();
    }

    private async Task<IQueryable<Employee>> ApplyEmployeeGroupRulesAsync(IQueryable<Employee> ruleQuery, Group group)
    {
        var ruleBasedEmployeeRules = group.GetRuleBasedEmployeeRules().ToList();
        var excluded = group.GetExcludedEmployeeIds();
        if (excluded.Length > 0)
            ruleQuery = ruleQuery.Where(employee => !Enumerable.Contains(excluded, employee.Id));

        // Apply role selections from rule-based configuration
        if (group.RuleBasedRoleIds.Count > 0)
        {
            ruleQuery = ruleQuery.Where(e => group.RuleBasedRoleIds.Contains(e.RoleId));
        }

        // Apply employee rules from rule-based configuration
        if (ruleBasedEmployeeRules.Count > 0)
        {
            var rules = ruleBasedEmployeeRules.Select(r => new EmployeeRuleDto
            {
                Field = r.Field,
                Operator = r.Operator,
                Conjunction = r.Conjunction,
                Value = r.Value
            }).ToList();

            ruleQuery = await _employeeAudienceRules.Value.ApplyAsync(ruleQuery, rules, MapEmployeeRuleField);
        }

        return ruleQuery;
    }

    #endregion

    #region Helper Methods

    private async Task<GroupDto> MapToDtoAsync(Group group)
    {
        var ruleBasedStudentRules = group.GetRuleBasedStudentRules().ToList();
        var ruleBasedEmployeeRules = group.GetRuleBasedEmployeeRules().ToList();
        var nameBasedStudentRules = group.GetNameBasedStudentRules().ToList();
        var nameBasedEmployeeRules = group.GetNameBasedEmployeeRules().ToList();

        // Check if there's any rule-based configuration
        var hasRuleBased = group.RuleBasedDivisionIds.Count > 0 ||
                           group.RuleBasedRoleIds.Count > 0 ||
                           ruleBasedStudentRules.Count > 0 ||
                           ruleBasedEmployeeRules.Count > 0;

        // Check if there's any name-based configuration
        var hasNameBased = group.NameBasedDivisionIds.Count > 0 ||
                           group.NameBasedRoleIds.Count > 0 ||
                           nameBasedStudentRules.Count > 0 ||
                           nameBasedEmployeeRules.Count > 0 ||
                           group.Members.Count > 0;

        // Resolve role names for both rule-based and name-based role IDs
        var allRoleIds = group.RuleBasedRoleIds.Concat(group.NameBasedRoleIds).Distinct().ToList();
        var roleMap = new Dictionary<Guid, string>();
        if (allRoleIds.Count > 0)
        {
            var roleQuery = await _roleRepository.Value.GetQueryableAsync();
            var roles = await AsyncExecuter.ToListAsync(roleQuery.Where(r => allRoleIds.Contains(r.Id)));
            roleMap = roles.ToDictionary(r => r.Id, r => r.Name);
        }

        // Build academic selections for both rule-based and name-based
        var ruleBasedAcademicSelection = hasRuleBased && group.RuleBasedDivisionIds.Count > 0
            ? await BuildAcademicSelectionAsync(group.RuleBasedDivisionIds)
            : null;
        var nameBasedAcademicSelection = hasNameBased && group.NameBasedDivisionIds.Count > 0
            ? await BuildAcademicSelectionAsync(group.NameBasedDivisionIds)
            : null;

        // Build name-based member details
        NameBasedSelectionResponseDto? nameBasedDto = null;
        if (hasNameBased)
        {
            nameBasedDto = new NameBasedSelectionResponseDto
            {
                AcademicSelection = nameBasedAcademicSelection,
                Roles = group.NameBasedRoleIds.Select(id => new RoleInfoDto
                {
                    Id = id,
                    Name = roleMap.GetValueOrDefault(id, string.Empty)
                }).ToList(),
                StudentFilters = nameBasedStudentRules.Select(r => new StudentRuleDto
                {
                    Id = r.Id,
                    Field = r.Field,
                    Operator = r.Operator,
                    Conjunction = r.Conjunction,
                    Value = r.Value
                }).ToList(),
                EmployeeFilters = nameBasedEmployeeRules.Select(r => new EmployeeRuleDto
                {
                    Id = r.Id,
                    Field = r.Field,
                    Operator = r.Operator,
                    Conjunction = r.Conjunction,
                    Value = r.Value
                }).ToList(),
                SelectedMembers = group.Members.Select(m => new GroupMemberDto
                {
                    Id = m.Id,
                    MemberType = m.MemberType,
                    MemberId = m.MemberId,
                    UserId = m.UserId
                }).ToList()
            };

            // Enrich with separate student and employee details
            await EnrichNameBasedMembersAsync(group, nameBasedDto);
        }

        var resolvedEmployeeCount = (await ResolveEmployeeMemberIdsAsync(group)).Count;
        var resolvedStudentCount = (await ResolveStudentMemberIdsAsync(group)).Count;
        var memberCount = resolvedEmployeeCount + resolvedStudentCount;

        return new GroupDto
        {
            Id = group.Id,
            TenantId = group.TenantId ?? Guid.Empty,
            AcademicYearId = group.AcademicYearId,
            Name = group.Name,
            Description = group.Description,
            RuleBased = hasRuleBased ? new RuleBasedSelectionResponseDto
            {
                AcademicSelection = ruleBasedAcademicSelection,
                Roles = group.RuleBasedRoleIds.Select(id => new RoleInfoDto
                {
                    Id = id,
                    Name = roleMap.GetValueOrDefault(id, string.Empty)
                }).ToList(),
                StudentFilters = ruleBasedStudentRules.Select(r => new StudentRuleDto
                {
                    Id = r.Id,
                    Field = r.Field,
                    Operator = r.Operator,
                    Conjunction = r.Conjunction,
                    Value = r.Value
                }).ToList(),
                EmployeeFilters = ruleBasedEmployeeRules.Select(r => new EmployeeRuleDto
                {
                    Id = r.Id,
                    Field = r.Field,
                    Operator = r.Operator,
                    Conjunction = r.Conjunction,
                    Value = r.Value
                }).ToList()
            } : null,
            NameBased = nameBasedDto,
            ExcludedStudentIds = group.GetExcludedStudentIds(),
            ExcludedEmployeeIds = group.GetExcludedEmployeeIds(),
            MemberCount = memberCount,
            StudentCount = resolvedStudentCount,
            EmployeeCount = resolvedEmployeeCount,
            CreationTime = group.CreationTime,
            CreatorId = group.CreatorId,
            LastModificationTime = group.LastModificationTime,
            LastModifierId = group.LastModifierId
        };
    }

    /// <summary>
    /// Enriches the NameBasedSelectionResponseDto with separate student and employee detail lists.
    /// Batch-fetches entities by their MemberIds to avoid N+1 queries.
    /// </summary>
    private async Task EnrichNameBasedMembersAsync(Group group, NameBasedSelectionResponseDto nameBasedDto)
    {
        var studentMemberIds = group.Members
            .Where(m => m.MemberType == GroupMemberType.Student)
            .Select(m => m.MemberId)
            .ToList();

        var employeeMemberIds = group.Members
            .Where(m => m.MemberType == GroupMemberType.Employee)
            .Select(m => m.MemberId)
            .ToList();

        // Batch-fetch students
        if (studentMemberIds.Count > 0)
        {
            var studentQuery = await _studentRepository.Value.GetQueryableAsync();
            var students = await AsyncExecuter.ToListAsync(
                studentQuery.Where(s => studentMemberIds.Contains(s.Id)));

            // Resolve standard, division, board, medium names in batch
            var standardIds = students.Where(s => s.StandardId.HasValue).Select(s => s.StandardId!.Value).Distinct().ToList();
            var divisionIds = students.Where(s => s.DivisionId.HasValue).Select(s => s.DivisionId!.Value).Distinct().ToList();
            var boardIds = students.Where(s => s.AcademicBoardId.HasValue).Select(s => s.AcademicBoardId!.Value).Distinct().ToList();
            var mediumIds = students.Select(s => s.AcademicMediumId).Distinct().ToList();

            var standardNames = new Dictionary<Guid, string>();
            var divisionNames = new Dictionary<Guid, string>();
            var boardNames = new Dictionary<Guid, string>();
            var mediumNames = new Dictionary<Guid, string>();

            if (standardIds.Count > 0)
            {
                var standardQuery = await _standardRepository.Value.GetQueryableAsync();
                var standards = await AsyncExecuter.ToListAsync(standardQuery.Where(s => standardIds.Contains(s.Id)));
                standardNames = standards.ToDictionary(s => s.Id, s => s.Name);
            }

            if (divisionIds.Count > 0)
            {
                var divisionQuery = await _divisionRepository.Value.GetQueryableAsync();
                var divisions = await AsyncExecuter.ToListAsync(divisionQuery.Where(d => divisionIds.Contains(d.Id)));
                divisionNames = divisions.ToDictionary(d => d.Id, d => d.Name);
            }

            if (boardIds.Count > 0)
            {
                var boardQuery = await _boardRepository.Value.GetQueryableAsync();
                var boards = await AsyncExecuter.ToListAsync(boardQuery.Where(b => boardIds.Contains(b.Id)));
                boardNames = boards.ToDictionary(b => b.Id, b => b.Type.ToString());
            }

            if (mediumIds.Count > 0)
            {
                var mediumQuery = await _mediumRepository.Value.GetQueryableAsync();
                var mediums = await AsyncExecuter.ToListAsync(mediumQuery.Where(m => mediumIds.Contains(m.Id)));
                mediumNames = mediums.ToDictionary(m => m.Id, m => m.Name);
            }

            nameBasedDto.Students = students.Select(s => new GroupMemberStudentDto
            {
                Id = s.Id,
                FirstName = s.FirstName,
                MiddleName = s.MiddleName,
                LastName = s.LastName,
                StudentName = string.Join(" ", new[] { s.FirstName, s.MiddleName, s.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))),
                StandardId = s.StandardId,
                StandardName = s.StandardId.HasValue && standardNames.TryGetValue(s.StandardId.Value, out var stdName) ? stdName : null,
                DivisionId = s.DivisionId,
                DivisionName = s.DivisionId.HasValue && divisionNames.TryGetValue(s.DivisionId.Value, out var divName) ? divName : null,
                AcademicBoardId = s.AcademicBoardId,
                AcademicBoardName = s.AcademicBoardId.HasValue && boardNames.TryGetValue(s.AcademicBoardId.Value, out var boardName) ? boardName : null,
                AcademicMediumId = s.AcademicMediumId,
                AcademicMediumName = mediumNames.TryGetValue(s.AcademicMediumId, out var medName) ? medName : null,
                Gender = s.AdditionalDetail?.Gender,
                GrNo = s.GrNo,
                RollNo = s.RollNo,
                Status = s.Status,
                PrimaryContactNo = s.ContactDetail?.PrimaryContactNo,
                Email = s.ContactDetail?.Email
            }).ToList();
        }

        // Batch-fetch employees
        if (employeeMemberIds.Count > 0)
        {
            var employeeQuery = await _employeeRepository.GetQueryableAsync();
            var employees = await AsyncExecuter.ToListAsync(
                employeeQuery.Where(e => employeeMemberIds.Contains(e.Id)));

            // Resolve role names in batch
            var roleIds = employees.Select(e => e.RoleId).Distinct().ToList();
            var roleNames = new Dictionary<Guid, string>();

            if (roleIds.Count > 0)
            {
                var roleQuery = await _roleRepository.Value.GetQueryableAsync();
                var roles = await AsyncExecuter.ToListAsync(roleQuery.Where(r => roleIds.Contains(r.Id)));
                roleNames = roles.ToDictionary(r => r.Id, r => r.Name);
            }

            nameBasedDto.Employees = employees.Select(e => new GroupMemberEmployeeDto
            {
                Id = e.Id,
                EmployeeCode = e.EmployeeCode,
                FirstName = e.FirstName,
                MiddleName = e.MiddleName,
                LastName = e.LastName,
                EmployeeName = string.Join(" ", new[] { e.FirstName, e.MiddleName, e.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))),
                Department = e.Department,
                Designation = e.Designation,
                RoleId = e.RoleId,
                RoleName = roleNames.TryGetValue(e.RoleId, out var roleName) ? roleName : null,
                GenderType = e.GenderType,
                MobileNo = e.MobileNo,
                Email = e.Email,
                EmployeeStatusType = e.EmployeeStatusType,
                UserId = e.UserId
            }).ToList();
        }

        // Also populate display names on SelectedMembers for backward compatibility
        foreach (var member in nameBasedDto.SelectedMembers)
        {
            if (member.MemberType == GroupMemberType.Student)
            {
                var studentDto = nameBasedDto.Students.FirstOrDefault(s => s.Id == member.MemberId);
                member.DisplayName = studentDto?.StudentName;
            }
            else if (member.MemberType == GroupMemberType.Employee)
            {
                var employeeDto = nameBasedDto.Employees.FirstOrDefault(e => e.Id == member.MemberId);
                member.DisplayName = employeeDto?.EmployeeName;
            }
        }

        nameBasedDto.StudentCount = nameBasedDto.Students.Count;
        nameBasedDto.EmployeeCount = nameBasedDto.Employees.Count;
    }

    /// <summary>
    /// Builds AcademicSelectionDto from division IDs by traversing the hierarchy
    /// Division → Standard (Class) → Stage → Medium → Board
    /// </summary>
    private async Task<AcademicSelectionDto> BuildAcademicSelectionAsync(List<Guid> divisionIds)
    {
        if (divisionIds.Count == 0)
            return new AcademicSelectionDto();

        // Get divisions with their Standards
        var divisionQuery = await _divisionRepository.Value.GetQueryableAsync();
        var divisions = await AsyncExecuter.ToListAsync(
            divisionQuery.Where(d => divisionIds.Contains(d.Id)));

        // Get unique Standard IDs
        var standardIds = divisions.Select(d => d.StandardId).Distinct().ToList();

        // Get Standards with their Stages
        var standardQuery = await _standardRepository.Value.GetQueryableAsync();
        var standards = await AsyncExecuter.ToListAsync(
            standardQuery.Where(s => standardIds.Contains(s.Id)));

        // Get unique Stage IDs
        var stageIds = standards.Select(s => s.EducationMediumStageId).Distinct().ToList();

        // Get Stages with their Mediums
        var stageQuery = await _stageRepository.Value.GetQueryableAsync();
        var stages = await AsyncExecuter.ToListAsync(
            stageQuery.Where(s => stageIds.Contains(s.Id)));

        // Get unique Medium IDs
        var mediumIds = stages.Select(s => s.EducationMediumId).Distinct().ToList();

        // Get Mediums with their Boards
        var mediumQuery = await _mediumRepository.Value.GetQueryableAsync();
        var mediums = await AsyncExecuter.ToListAsync(
            mediumQuery.Where(m => mediumIds.Contains(m.Id)));

        // Get unique Board IDs
        var boardIds = mediums.Select(m => m.EducationBoardId).Distinct().ToList();

        return new AcademicSelectionDto
        {
            Boards = boardIds,
            Mediums = mediumIds,
            Stages = stageIds,
            Classes = standardIds,
            Divisions = divisionIds
        };
    }

    private static IEnumerable<CreateGroupMemberDto> GetDistinctMembers(IEnumerable<CreateGroupMemberDto> members)
    {
        return members
            .Where(member => member.MemberId != Guid.Empty)
            .GroupBy(member => new { member.MemberType, member.MemberId })
            .Select(group => group.First());
    }

    private static Expression<Func<Employee, bool>> IsActiveEmployeeExpression()
    {
        return employee =>
            !employee.EmployeeStatusType.HasValue ||
            employee.EmployeeStatusType == EmployeeStatusType.Active;
    }

    private static int GetSelectionCandidateLimit(PagedAndSortedResultRequestDto input)
    {
        var skipCount = Math.Max(input.SkipCount, 0);
        var maxResultCount = Math.Max(input.MaxResultCount, 0);
        return skipCount + maxResultCount;
    }

    private async Task ValidateConfiguredRulesAsync(GroupAudienceDto input)
    {
        var students = (input.RuleBased?.StudentFilters ?? []).Concat(input.NameBased?.StudentFilters ?? []);
        var employees = (input.RuleBased?.EmployeeFilters ?? []).Concat(input.NameBased?.EmployeeFilters ?? []);
        await CheckRuleAccessAsync(students.Select(rule => rule.Field), employees.Select(rule => rule.Field));

        foreach (var rule in students)
        {
            ValidateConjunction(rule.Conjunction);
            ValidateStudentRule(rule.Field, rule.Operator, rule.Value);
            rule.Value = rule.Value.Trim();
        }
        foreach (var rule in employees)
        {
            ValidateConjunction(rule.Conjunction);
            ValidateEmployeeRule(rule.Field, rule.Operator, rule.Value);
            rule.Value = rule.Value.Trim();
        }
    }

    private async Task CheckRuleAccessAsync(IEnumerable<StudentRuleField> studentFields,
        IEnumerable<EmployeeRuleField> employeeFields)
    {
        var selected = studentFields.Select(field => (int)field).ToHashSet();
        foreach (var source in RuleFieldsAppService.RestrictedStudentFields)
        {
            if (source.Fields.Any(field => selected.Contains(field.FieldValue)))
                await AuthorizationService.CheckAsync(source.Permission);
        }
        if (employeeFields.Any(EmployeeAudienceRules.IsAttendanceField))
            await AuthorizationService.CheckAsync(RuleFieldsAppService.EmployeeAttendanceView);
        if (employeeFields.Any(EmployeeAudienceRules.IsProfileField))
            await AuthorizationService.CheckAsync(RuleFieldsAppService.StaffRecordsView);
    }

    private static void ValidateConjunction(RuleConjunction conjunction)
    {
        if (!Enum.IsDefined(conjunction))
            throw new AbpValidationException("Invalid audience rule connector.");
    }

    private static void ValidateStudentRule(StudentRuleField field, RuleOperator operation, string value) =>
        StudentAudienceRules.Validate(RuleFieldsAppService.BaseStudentFields
            .Concat(RuleFieldsAppService.RestrictedStudentFields.SelectMany(source => source.Fields))
            .FirstOrDefault(item => item.FieldValue == (int)field), operation, value);

    private static void ValidateEmployeeRule(EmployeeRuleField field, RuleOperator operation, string value) =>
        StudentAudienceRules.Validate(RuleFieldsAppService.BaseEmployeeFields
            .Concat(RuleFieldsAppService.EmployeeProfileFields).Concat(RuleFieldsAppService.EmployeeAttendanceFields)
            .FirstOrDefault(item => item.FieldValue == (int)field), operation, value);

    private static string MapEmployeeRuleField(EmployeeRuleField field)
    {
        return field switch
        {
            EmployeeRuleField.Department => "Department",
            EmployeeRuleField.Role => "RoleId",
            EmployeeRuleField.EmploymentType => "EmployeeGroup",
            EmployeeRuleField.Name => nameof(Employee.FirstName),
            EmployeeRuleField.Gender => "GenderType",
            EmployeeRuleField.LastName => nameof(Employee.LastName),
            EmployeeRuleField.Designation => nameof(Employee.Designation),
            EmployeeRuleField.JoiningDate => nameof(Employee.DateOfJoining),
            EmployeeRuleField.Shift => "Shift.ShiftName",
            EmployeeRuleField.ReportingManagerCode => "ReportingManager.EmployeeCode",
            EmployeeRuleField.EmployeeAccountLinked => "UserId.HasValue",
            _ => string.Empty
        };
    }

    #endregion
}
