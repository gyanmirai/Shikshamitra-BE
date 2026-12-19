using System;
using System.Linq;
using System.Linq.Expressions;
using ShikshaMitra.Application.Communication;
using ShikshaMitra.Application.Contracts.Groups;
using Volo.Abp;

namespace ShikshaMitra.Application.Groups;

public partial class GroupAppService
{
    private static readonly Expression<Func<GroupAudienceRosterMemberDto, string?>> ClassDivisionSelector = member =>
        string.IsNullOrEmpty(member.StandardName) ? member.DivisionName :
        string.IsNullOrEmpty(member.DivisionName) ? member.StandardName : member.StandardName + " / " + member.DivisionName;

    private static Expression<Func<GroupAudienceRosterMemberDto, bool>>[] ReadAudienceColumnFilters(string? json)
    {
        var groups = CommunicationColumnFilter.Read(json, "displayName", "classDivision", "designation", "isDirect");
        return groups.Select(group =>
        {
            var member = Expression.Parameter(typeof(GroupAudienceRosterMemberDto), "member");
            var alternatives = group.SelectMany(AudienceFilterPredicates)
                .Select(predicate => (Expression)Expression.Invoke(predicate, member));
            return Expression.Lambda<Func<GroupAudienceRosterMemberDto, bool>>(
                alternatives.Aggregate(Expression.OrElse), member);
        }).ToArray();
    }

    private static Expression<Func<GroupAudienceRosterMemberDto, bool>>[] AudienceFilterPredicates(CommunicationColumnFilter filter)
    {
        if (filter.Column == "isDirect")
        {
            if (filter.Type != "equals" || !bool.TryParse(filter.Value.ToString(), out var direct))
                throw new UserFriendlyException("Choose valid column filters.");
            return [member => member.IsDirect == direct];
        }

        if (filter.TextValue is not { Length: > 0 } term)
            throw new UserFriendlyException("Choose valid column filters.");
        term = term.ToLowerInvariant();
        Expression<Func<string?, bool>> match = filter.Type switch
        {
            "contains" => text => text != null && text.ToLower().Contains(term),
            "equals" => text => text != null && text.ToLower() == term,
            "startsWith" => text => text != null && text.ToLower().StartsWith(term),
            "endsWith" => text => text != null && text.ToLower().EndsWith(term),
            _ => throw new UserFriendlyException("Choose valid column filters."),
        };

        Expression<Func<GroupAudienceRosterMemberDto, string?>>[] selectors = filter.Column switch
        {
            "displayName" => [member => member.DisplayName, member => member.Identifier,
                member => member.GrNumber, member => member.RollNumber],
            "classDivision" => [ClassDivisionSelector],
            "designation" => [member => member.Designation],
            _ => throw new UserFriendlyException("Choose valid column filters."),
        };
        return selectors.Select(selector => Expression.Lambda<Func<GroupAudienceRosterMemberDto, bool>>(
            Expression.Invoke(match, selector.Body), selector.Parameters)).ToArray();
    }

    private static IQueryable<GroupAudienceRosterMemberDto> ApplyAudienceColumnFilters(
        IQueryable<GroupAudienceRosterMemberDto> query, Expression<Func<GroupAudienceRosterMemberDto, bool>>[] filters) =>
        filters.Aggregate(query, (current, filter) => current.Where(filter));

    private static IOrderedQueryable<GroupAudienceRosterMemberDto> OrderAudienceRoster(
        IQueryable<GroupAudienceRosterMemberDto> query, string sorting)
    {
        var parts = sorting.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[1] is not ("asc" or "desc"))
            throw new UserFriendlyException("Choose valid audience sorting.");

        var descending = parts[1] == "desc";
        var ordered = parts[0] switch
        {
            "displayName" => OrderRosterBy(query, member => member.DisplayName, descending),
            "classDivision" => OrderRosterBy(query, ClassDivisionSelector, descending),
            "designation" => OrderRosterBy(query, member => member.Designation, descending),
            "isDirect" => OrderRosterBy(query, member => !member.IsDirect, descending),
            _ => throw new UserFriendlyException("Choose valid audience sorting."),
        };
        return ordered.ThenBy(member => member.DisplayName).ThenBy(member => member.MemberType).ThenBy(member => member.Id);
    }

    private static IOrderedQueryable<GroupAudienceRosterMemberDto> OrderRosterBy<TKey>(
        IQueryable<GroupAudienceRosterMemberDto> query,
        Expression<Func<GroupAudienceRosterMemberDto, TKey>> key, bool descending) =>
        descending ? query.OrderByDescending(key) : query.OrderBy(key);
}
