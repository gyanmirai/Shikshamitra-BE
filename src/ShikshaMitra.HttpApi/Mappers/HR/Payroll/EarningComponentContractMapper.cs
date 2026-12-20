using System;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.Application.Dtos;
using static ShikshaMitra.Mappers.HR.Payroll.PayrollComponentMapping;

namespace ShikshaMitra.Mappers.HR.Payroll;

public static class EarningComponentContractMapper
{
    public static CreateEarningComponentDto ToCreateDto(EarningComponentCreateRequestDto request) =>
        Map(request, new CreateEarningComponentDto());

    public static UpdateEarningComponentDto ToUpdateDto(EarningComponentUpdateRequestDto request, int existingDisplayOrder = 0) =>
        Map(request, new UpdateEarningComponentDto
        {
            DisplayOrder = existingDisplayOrder,
            ApplyMode = ParseApplyMode(request.ApplyMode),
            EffectiveMonth = request.EffectiveMonth,
            PreviewHash = request.PreviewHash
        });

    private static T Map<T>(EarningComponentCreateRequestDto request, T dto) where T : CreateEarningComponentDto
    {
        dto.Name = request.EarningComponentName;
        dto.Description = request.Description;
        dto.ComponentType = ParseEarningType(request.EarningType);
        dto.CalculationType = ParseCalculationType(request.CalculationType);
        dto.Amount = request.Amount;
        dto.Percentage = request.Percentage;
        dto.SelectedEarningComponentId = request.SelectedEarningComponentId;
        dto.DependOn = InferDependency(dto.CalculationType, request.CalculationBase, request.SelectedEarningComponentId);
        dto.VisibleInPayslip = request.VisibleInPayslip;
        return dto;
    }

    public static EarningComponentPaginatedResponseDto ToPaginatedResponse(
        PagedResultDto<EarningComponentDto> pagedResult, int page, int pageSize)
    {
        var totalPages = pageSize > 0
            ? (int)Math.Ceiling((double)pagedResult.TotalCount / pageSize)
            : 0;

        return new EarningComponentPaginatedResponseDto
        {
            TotalCount = (int)pagedResult.TotalCount,
            CurrentPage = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            Items = pagedResult.Items.Select(ToResponseDto).ToList()
        };
    }

    public static EarningComponentResponseDto ToResponseDto(EarningComponentDto dto)
    {
        return new EarningComponentResponseDto
        {
            Id = dto.Id,
            EarningComponentName = dto.Name,
            Description = dto.Description,
            EarningType = dto.ComponentType.ToString().ToUpperInvariant(),
            CalculationType = dto.CalculationType.ToString().ToUpperInvariant(),
            CalculationBase = dto.CalculationType == CalculationType.Percentage
                ? (dto.DependOn == ComponentDependency.Gross ? "GROSS" : "COMPONENT") : null,
            Amount = dto.Amount,
            Percentage = dto.Percentage,
            SelectedEarningComponentId = dto.SelectedEarningComponentId,
            VisibleInPayslip = dto.VisibleInPayslip,
            CustomComponent = dto.SelectedEarningComponentId.HasValue
                ? new CustomComponentDto
                {
                    Id = dto.SelectedEarningComponentId.Value,
                    ComponentName = dto.SelectedEarningComponentName ?? string.Empty,
                    ComponentOf = dto.DependOn.ToString().ToUpperInvariant(),
                    Description = dto.SelectedEarningComponentDescription,
                    VisibleInPayslip = dto.SelectedEarningComponentVisibleInPayslip ?? dto.VisibleInPayslip
                }
                : null
        };
    }

    private static EarningComponentType ParseEarningType(string earningType)
    {
        var normalized = (earningType ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "FIXED" => EarningComponentType.Fixed,
            "VARIABLE" => EarningComponentType.Variable,
            _ => throw CreateValidationException(
                "earningType",
                $"earningType must be FIXED or VARIABLE, got: '{earningType}'.")
        };
    }
}
