using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using ShikshaMitra.Application.Contracts.Groups;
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
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace ShikshaMitra.Application.Groups;

/// <summary>
/// Application service for Group management including CRUD and member resolution
/// </summary>
[RemoteService(false)]

public class GroupAppService : ApplicationService, IGroupAppService
{
    private readonly IRepository<Group, Guid> _repository;
    private readonly IGroupRepository _groupRepository;
    private readonly IRepository<Student, Guid> _studentRepository;
    private readonly IRepository<Employee, Guid> _employeeRepository;
    private readonly IRepository<IdentityRole, Guid> _roleRepository;
    private readonly IRepository<Standard, Guid> _standardRepository;
    private readonly IRepository<Division, Guid> _divisionRepository;
    private readonly IRepository<EducationMediumStage, Guid> _stageRepository;
    private readonly IRepository<EducationMedium, Guid> _mediumRepository;
    private readonly IRepository<EducationBoard, Guid> _boardRepository;
    private readonly StudentAudienceRules _studentAudienceRules;
    private readonly EmployeeAudienceRules _employeeAudienceRules;

    public GroupAppService(
        IRepository<Group, Guid> repository,
        IGroupRepository groupRepository,
        IRepository<Student, Guid> studentRepository,
        IRepository<Employee, Guid> employeeRepository,
        IRepository<IdentityRole, Guid> roleRepository,
        IRepository<Standard, Guid> standardRepository,
        IRepository<Division, Guid> divisionRepository,
        IRepository<EducationMediumStage, Guid> stageRepository,
        IRepository<EducationMedium, Guid> mediumRepository,
        IRepository<EducationBoard, Guid> boardRepository,
        StudentAudienceRules studentAudienceRules,
        EmployeeAudienceRules employeeAudienceRules)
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

    public async Task<GroupDto> GetAsync(Guid id)
    {
        var group = await _groupRepository.GetWithDetailsAsync(id);
        if (group == null)
            throw new UserFriendlyException($"Group with ID {id} not found.");

        return await MapToDtoAsync(group);
    }

    public async Task<PagedResultDto<GroupDto>> GetListAsync(GetGroupListRequestDto input)
    {
        var totalCount = await _groupRepository.GetCountAsync(
            input.AcademicYearId,
            input.Filter);

        if (!input.IncludeDetails)
        {
            var lightweightDtos = new List<GroupDto>();
            var groupsWithCounts = await _groupRepository.GetListWithDetailsAsync(
                input.AcademicYearId,
                input.Filter,
                input.SkipCount,
                input.MaxResultCount);

            foreach (var group in groupsWithCounts)
            {
                var countDto = await MapToDtoAsync(group);

                lightweightDtos.Add(new GroupDto
                {
                    Id = group.Id,
                    TenantId = group.TenantId ?? Guid.Empty,
                    AcademicYearId = group.AcademicYearId,
                    Name = group.Name,
                    Description = group.Description,
                    MemberCount = countDto.MemberCount,
                    StudentCount = countDto.StudentCount,
                    EmployeeCount = countDto.EmployeeCount,
                    CreationTime = group.CreationTime,
                    CreatorId = group.CreatorId,
                    LastModificationTime = group.LastModificationTime,
                    LastModifierId = group.LastModifierId
                });
            }

            return new PagedResultDto<GroupDto>(totalCount, lightweightDtos);
        }

        var groups = await _groupRepository.GetListWithDetailsAsync(
            input.AcademicYearId,
            input.Filter,
            input.SkipCount,
            input.MaxResultCount);

        var dtos = new List<GroupDto>();
        foreach (var group in groups)
        {
            var dto = await MapToDtoAsync(group);
            dtos.Add(dto);
        }

        return new PagedResultDto<GroupDto>(totalCount, dtos);
    }

    public async Task<GroupDto> CreateAsync(Guid academicYearId, CreateUpdateGroupDto input)
    {
        await ValidateConfiguredRulesAsync(input);
        // Check for duplicate name
        if (await _groupRepository.ExistsByNameAsync(academicYearId, input.Name))
            throw new UserFriendlyException($"A group with name '{input.Name}' already exists.");

        // Extract division and role IDs for each selection type
        var ruleBasedDivisionIds = input.RuleBased?.DivisionIds ?? new List<Guid>();
        var ruleBasedRoleIds = input.RuleBased?.RoleIds ?? new List<Guid>();
        var nameBasedDivisionIds = input.NameBased?.DivisionIds ?? new List<Guid>();
        var nameBasedRoleIds = input.NameBased?.RoleIds ?? new List<Guid>();

        var group = Group.Create(
            GuidGenerator.Create(),
            CurrentTenant.Id,
            academicYearId,
            input.Name,
            input.Description,
            ruleBasedDivisionIds,
            ruleBasedRoleIds,
            nameBasedDivisionIds,
            nameBasedRoleIds);

        // Add rule-based student rules
        if (input.RuleBased?.StudentFilters != null)
        {
            foreach (var rule in input.RuleBased.StudentFilters)
            {
                group.AddStudentRule(new GroupStudentRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.RuleBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Add rule-based employee rules
        if (input.RuleBased?.EmployeeFilters != null)
        {
            foreach (var rule in input.RuleBased.EmployeeFilters)
            {
                group.AddEmployeeRule(new GroupEmployeeRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.RuleBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Add name-based student rules (for filtering context)
        if (input.NameBased?.StudentFilters != null)
        {
            foreach (var rule in input.NameBased.StudentFilters)
            {
                group.AddStudentRule(new GroupStudentRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.NameBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Add name-based employee rules (for filtering context)
        if (input.NameBased?.EmployeeFilters != null)
        {
            foreach (var rule in input.NameBased.EmployeeFilters)
            {
                group.AddEmployeeRule(new GroupEmployeeRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.NameBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Add manually selected members (from name-based selection)
        if (input.NameBased?.SelectedMembers != null)
        {
            foreach (var member in GetDistinctMembers(input.NameBased.SelectedMembers))
            {
                await EnsureSelectableMemberAsync(member);
                var userId = member.UserId ?? await ResolveUserIdAsync(member.MemberType, member.MemberId);
                group.AddMember(new GroupMember(
                    GuidGenerator.Create(),
                    group.Id,
                    member.MemberType,
                    member.MemberId,
                    userId));
            }
        }

        await _repository.InsertAsync(group, autoSave: true);

        return await GetAsync(group.Id);
    }

    public async Task<GroupDto> UpdateAsync(Guid id, Guid academicYearId, CreateUpdateGroupDto input)
    {
        var group = await _groupRepository.GetWithDetailsAsync(id);
        if (group == null)
            throw new UserFriendlyException($"Group with ID {id} not found.");

        await ValidateConfiguredRulesAsync(input);

        // Check for duplicate name (excluding current group)
        if (await _groupRepository.ExistsByNameAsync(academicYearId, input.Name, id))
            throw new UserFriendlyException($"A group with name '{input.Name}' already exists.");

        // Update basic info
        group.Update(input.Name, input.Description);

        // Update division and role IDs
        var ruleBasedDivisionIds = input.RuleBased?.DivisionIds ?? new List<Guid>();
        var ruleBasedRoleIds = input.RuleBased?.RoleIds ?? new List<Guid>();
        var nameBasedDivisionIds = input.NameBased?.DivisionIds ?? new List<Guid>();
        var nameBasedRoleIds = input.NameBased?.RoleIds ?? new List<Guid>();

        group.UpdateRuleBasedSelection(ruleBasedDivisionIds, ruleBasedRoleIds);
        group.UpdateNameBasedSelection(nameBasedDivisionIds, nameBasedRoleIds);

        // Update rule-based student rules
        group.ClearStudentRules(GroupSelectionType.RuleBased);
        if (input.RuleBased?.StudentFilters != null)
        {
            foreach (var rule in input.RuleBased.StudentFilters)
            {
                group.AddStudentRule(new GroupStudentRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.RuleBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Update rule-based employee rules
        group.ClearEmployeeRules(GroupSelectionType.RuleBased);
        if (input.RuleBased?.EmployeeFilters != null)
        {
            foreach (var rule in input.RuleBased.EmployeeFilters)
            {
                group.AddEmployeeRule(new GroupEmployeeRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.RuleBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Update name-based student rules
        group.ClearStudentRules(GroupSelectionType.NameBased);
        if (input.NameBased?.StudentFilters != null)
        {
            foreach (var rule in input.NameBased.StudentFilters)
            {
                group.AddStudentRule(new GroupStudentRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.NameBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Update name-based employee rules
        group.ClearEmployeeRules(GroupSelectionType.NameBased);
        if (input.NameBased?.EmployeeFilters != null)
        {
            foreach (var rule in input.NameBased.EmployeeFilters)
            {
                group.AddEmployeeRule(new GroupEmployeeRule(
                    GuidGenerator.Create(),
                    group.Id,
                    GroupSelectionType.NameBased,
                    rule.Field,
                    rule.Operator,
                    rule.Value));
            }
        }

        // Update members (only from name-based selection)
        group.ClearMembers();
        if (input.NameBased?.SelectedMembers != null)
        {
            foreach (var member in GetDistinctMembers(input.NameBased.SelectedMembers))
            {
                await EnsureSelectableMemberAsync(member);
                var userId = member.UserId ?? await ResolveUserIdAsync(member.MemberType, member.MemberId);
                group.AddMember(new GroupMember(
                    GuidGenerator.Create(),
                    group.Id,
                    member.MemberType,
                    member.MemberId,
                    userId));
            }
        }

        await _repository.UpdateAsync(group, autoSave: true);

        return await GetAsync(id);
    }

    public async Task DeleteAsync(Guid id)
    {
        await _repository.DeleteAsync(id);
    }

    #endregion

    #region User Selection for Name-Based Groups

    public async Task<PagedResultDto<UserSelectionDto>> GetUsersForSelectionAsync(GetUsersForSelectionDto input)
    {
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
        var query = await _studentRepository.GetQueryableAsync();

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
                Value = f.Value
            }).ToList();

            foreach (var rule in studentRules)
                ValidateStudentRule(rule.Field, rule.Operator, rule.Value);
            query = await _studentAudienceRules.ApplyAsync(query, input.AcademicYearId, studentRules);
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
            (await _standardRepository.GetQueryableAsync()).Where(s => standardIds.Contains(s.Id)));
        var divisions = await AsyncExecuter.ToListAsync(
            (await _divisionRepository.GetQueryableAsync()).Where(d => divisionIds.Contains(d.Id)));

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
                Value = f.Value
            }).ToList();

            foreach (var rule in employeeRules)
                ValidateEmployeeRule(rule.Field, rule.Operator, rule.Value);
            query = RuleQueryBuilder.ApplyEmployeeRules(query, employeeRules, MapEmployeeRuleField);
            query = await _employeeAudienceRules.ApplyScopeAndAttendanceAsync(query, employeeRules);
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
            (await _roleRepository.GetQueryableAsync()).Where(r => roleIds.Contains(r.Id)));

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
        var group = await _groupRepository.GetWithDetailsAsync(groupId);
        if (group == null)
            throw new UserFriendlyException($"Group with ID {groupId} not found.");

        return await ResolveGroupMembersAsync(group);
    }

    public async Task<GroupAudienceMembers> GetGroupAudienceAsync(Guid groupId)
    {
        var group = await _groupRepository.GetWithDetailsAsync(groupId)
            ?? throw new UserFriendlyException($"Group with ID {groupId} not found.");
        await CheckRuleAccessAsync(group.GetRuleBasedStudentRules().Select(rule => rule.Field),
            group.GetRuleBasedEmployeeRules().Select(rule => rule.Field));

        return new GroupAudienceMembers(await ResolveStudentMemberIdsAsync(group), await ResolveEmployeeMembersAsync(group));
    }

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
        var group = await _groupRepository.GetWithDetailsAsync(groupId);
        if (group == null)
            return 0;

        return await GetGroupMemberCountInternalAsync(group);
    }

    public async Task<List<Guid>> GetUserGroupIdsAsync(Guid userId, Guid? academicYearId = null)
    {
        var query = await _repository.GetQueryableAsync();
        if (academicYearId.HasValue)
        {
            query = query.Where(group => group.AcademicYearId == academicYearId.Value);
        }

        var groups = await AsyncExecuter.ToListAsync(query);
        var userGroupIds = new List<Guid>();

        foreach (var group in groups)
        {
            var groupWithDetails = await _groupRepository.GetWithDetailsAsync(group.Id);
            if (groupWithDetails == null)
                continue;

            var members = await ResolveGroupMembersAsync(groupWithDetails);
            if (members.Contains(userId))
            {
                userGroupIds.Add(group.Id);
            }
        }

        return userGroupIds;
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

        var memberUserIds = group.Members
            .Where(member => member.MemberType == GroupMemberType.Student && member.UserId.HasValue)
            .Select(member => member.UserId!.Value);

        return memberUserIds.Distinct().ToList();
    }

    private async Task<List<Guid>> ResolveStudentMemberIdsAsync(Group group)
    {
        var ruleBasedStudentRules = group.GetRuleBasedStudentRules().ToList();
        var studentIds = new HashSet<Guid>(group.Members
            .Where(member => member.MemberType == GroupMemberType.Student)
            .Select(member => member.MemberId));

        // If no rule-based division selections and no student rules, skip students
        if (group.RuleBasedDivisionIds.Count == 0 && ruleBasedStudentRules.Count == 0)
            return studentIds.ToList();

        var query = await _studentRepository.GetQueryableAsync();

        // Filter by academic year
        query = query.Where(s => s.AcademicYearId == group.AcademicYearId);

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
                Value = r.Value
            }).ToList();

            query = await _studentAudienceRules.ApplyAsync(query, group.AcademicYearId, rules);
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
        var ruleBasedEmployeeRules = group.GetRuleBasedEmployeeRules().ToList();
        var manualEmployeeIds = group.Members
            .Where(member => member.MemberType == GroupMemberType.Employee)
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

        var ruleQuery = await _employeeRepository.GetQueryableAsync();
        ruleQuery = ruleQuery.Where(IsActiveEmployeeExpression());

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
                Value = r.Value
            }).ToList();

            ruleQuery = RuleQueryBuilder.ApplyEmployeeRules(ruleQuery, rules, MapEmployeeRuleField);
            ruleQuery = await _employeeAudienceRules.ApplyScopeAndAttendanceAsync(ruleQuery, rules);
        }

        employeeIds.UnionWith(await AsyncExecuter.ToListAsync(ruleQuery.Select(employee => employee.Id)));

        return employeeIds.ToList();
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
            var roleQuery = await _roleRepository.GetQueryableAsync();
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
                    Value = r.Value
                }).ToList(),
                EmployeeFilters = nameBasedEmployeeRules.Select(r => new EmployeeRuleDto
                {
                    Id = r.Id,
                    Field = r.Field,
                    Operator = r.Operator,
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
                    Value = r.Value
                }).ToList(),
                EmployeeFilters = ruleBasedEmployeeRules.Select(r => new EmployeeRuleDto
                {
                    Id = r.Id,
                    Field = r.Field,
                    Operator = r.Operator,
                    Value = r.Value
                }).ToList()
            } : null,
            NameBased = nameBasedDto,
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
            var studentQuery = await _studentRepository.GetQueryableAsync();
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
                var standardQuery = await _standardRepository.GetQueryableAsync();
                var standards = await AsyncExecuter.ToListAsync(standardQuery.Where(s => standardIds.Contains(s.Id)));
                standardNames = standards.ToDictionary(s => s.Id, s => s.Name);
            }

            if (divisionIds.Count > 0)
            {
                var divisionQuery = await _divisionRepository.GetQueryableAsync();
                var divisions = await AsyncExecuter.ToListAsync(divisionQuery.Where(d => divisionIds.Contains(d.Id)));
                divisionNames = divisions.ToDictionary(d => d.Id, d => d.Name);
            }

            if (boardIds.Count > 0)
            {
                var boardQuery = await _boardRepository.GetQueryableAsync();
                var boards = await AsyncExecuter.ToListAsync(boardQuery.Where(b => boardIds.Contains(b.Id)));
                boardNames = boards.ToDictionary(b => b.Id, b => b.Type.ToString());
            }

            if (mediumIds.Count > 0)
            {
                var mediumQuery = await _mediumRepository.GetQueryableAsync();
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
                var roleQuery = await _roleRepository.GetQueryableAsync();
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
        var divisionQuery = await _divisionRepository.GetQueryableAsync();
        var divisions = await AsyncExecuter.ToListAsync(
            divisionQuery.Where(d => divisionIds.Contains(d.Id)));

        // Get unique Standard IDs
        var standardIds = divisions.Select(d => d.StandardId).Distinct().ToList();

        // Get Standards with their Stages
        var standardQuery = await _standardRepository.GetQueryableAsync();
        var standards = await AsyncExecuter.ToListAsync(
            standardQuery.Where(s => standardIds.Contains(s.Id)));

        // Get unique Stage IDs
        var stageIds = standards.Select(s => s.EducationMediumStageId).Distinct().ToList();

        // Get Stages with their Mediums
        var stageQuery = await _stageRepository.GetQueryableAsync();
        var stages = await AsyncExecuter.ToListAsync(
            stageQuery.Where(s => stageIds.Contains(s.Id)));

        // Get unique Medium IDs
        var mediumIds = stages.Select(s => s.EducationMediumId).Distinct().ToList();

        // Get Mediums with their Boards
        var mediumQuery = await _mediumRepository.GetQueryableAsync();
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

    private async Task<Guid?> ResolveUserIdAsync(GroupMemberType memberType, Guid memberId)
    {
        if (memberType == GroupMemberType.Employee)
        {
            var employee = await _employeeRepository.FindAsync(memberId);
            return employee?.UserId;
        }

        // Students typically don't have UserId, return null
        return null;
    }

    private static IEnumerable<CreateGroupMemberDto> GetDistinctMembers(IEnumerable<CreateGroupMemberDto> members)
    {
        return members
            .Where(member => member.MemberId != Guid.Empty)
            .GroupBy(member => new { member.MemberType, member.MemberId })
            .Select(group => group.First());
    }

    private async Task EnsureSelectableMemberAsync(CreateGroupMemberDto member)
    {
        if (member.MemberType != GroupMemberType.Employee)
            return;

        var employee = await _employeeRepository.FindAsync(member.MemberId);
        if (employee == null)
        {
            throw new UserFriendlyException($"Employee with ID {member.MemberId} not found.");
        }

        if (!IsActiveEmployee(employee))
        {
            throw new UserFriendlyException("Only active employees can be added to calendar groups.");
        }
    }

    private static Expression<Func<Employee, bool>> IsActiveEmployeeExpression()
    {
        return employee =>
            !employee.EmployeeStatusType.HasValue ||
            employee.EmployeeStatusType == EmployeeStatusType.Active;
    }

    private static bool IsActiveEmployee(Employee employee)
    {
        return !employee.EmployeeStatusType.HasValue ||
               employee.EmployeeStatusType == EmployeeStatusType.Active;
    }

    private static int GetSelectionCandidateLimit(PagedAndSortedResultRequestDto input)
    {
        var skipCount = Math.Max(input.SkipCount, 0);
        var maxResultCount = Math.Max(input.MaxResultCount, 0);
        return skipCount + maxResultCount;
    }

    private async Task ValidateConfiguredRulesAsync(CreateUpdateGroupDto input)
    {
        var students = (input.RuleBased?.StudentFilters ?? []).Concat(input.NameBased?.StudentFilters ?? []);
        var employees = (input.RuleBased?.EmployeeFilters ?? []).Concat(input.NameBased?.EmployeeFilters ?? []);
        await CheckRuleAccessAsync(students.Select(rule => rule.Field), employees.Select(rule => rule.Field));

        foreach (var rule in students)
        {
            ValidateStudentRule(rule.Field, rule.Operator, rule.Value);
            rule.Value = rule.Value.Trim();
        }
        foreach (var rule in employees)
        {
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

    private static void ValidateStudentRule(StudentRuleField field, RuleOperator operation, string value) =>
        StudentAudienceRules.Validate(RuleFieldsAppService.RestrictedStudentFields.SelectMany(source => source.Fields)
            .FirstOrDefault(item => item.FieldValue == (int)field), operation, value);

    private static void ValidateEmployeeRule(EmployeeRuleField field, RuleOperator operation, string value) =>
        StudentAudienceRules.Validate(RuleFieldsAppService.EmployeeProfileFields.Concat(RuleFieldsAppService.EmployeeAttendanceFields)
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
