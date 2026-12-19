using System;
using System.Linq;
using ShikshaMitra.HR.Payroll.Settings;
using Volo.Abp.Application.Dtos;
using static ShikshaMitra.Mappers.HR.Payroll.PayrollComponentMapping;

namespace ShikshaMitra.Mappers.HR.Payroll;

public static class DeductionComponentContractMapper
{
    public static CreateDeductionComponentDto ToCreateDto(DeductionComponentCreateRequestDto request) =>
        Map(request, new CreateDeductionComponentDto());

    public static UpdateDeductionComponentDto ToUpdateDto(DeductionComponentUpdateRequestDto request, int existingDisplayOrder = 0) =>
        Map(request, new UpdateDeductionComponentDto
        {
            DisplayOrder = existingDisplayOrder,
            ApplyMode = ParseApplyMode(request.ApplyMode),
            EffectiveMonth = request.EffectiveMonth,
            PreviewHash = request.PreviewHash
        });

    private static T Map<T>(DeductionComponentCreateRequestDto request, T dto) where T : CreateDeductionComponentDto
    {
        dto.Name = request.DeductionComponentName;
        dto.Description = request.Description;
        dto.ComponentType = ParseDeductionType(request.DeductionType);
        dto.CalculationType = ParseCalculationType(request.CalculationType);
        dto.Amount = request.Amount;
        dto.Percentage = request.Percentage;
        dto.SelectedDeductionComponentId = request.SelectedDeductionComponentId;
        dto.DependOn = InferDependency(dto.CalculationType, request.CalculationBase, request.SelectedDeductionComponentId);
        dto.VisibleInPayslip = request.VisibleInPayslip;
        return dto;
    }

    public static DeductionComponentPaginatedResponseDto ToPaginatedResponse(
        PagedResultDto<DeductionComponentDto> pagedResult, int page, int pageSize)
    {
        var totalPages = pageSize > 0
            ? (int)Math.Ceiling((double)pagedResult.TotalCount / pageSize)
            : 0;

        return new DeductionComponentPaginatedResponseDto
        {
            TotalCount = (int)pagedResult.TotalCount,
            CurrentPage = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            Items = pagedResult.Items.Select(ToResponseDto).ToList()
        };
    }

    public static DeductionComponentResponseDto ToResponseDto(DeductionComponentDto dto)
    {
        return new DeductionComponentResponseDto
        {
            Id = dto.Id,
            DeductionComponentName = dto.Name,
            Description = dto.Description,
            DeductionType = dto.ComponentType.ToString().ToUpperInvariant(),
            CalculationType = dto.CalculationType.ToString().ToUpperInvariant(),
            CalculationBase = dto.CalculationType == CalculationType.Percentage
                ? (dto.DependOn == ComponentDependency.Gross ? "GROSS" : "COMPONENT") : null,
            Amount = dto.Amount,
            Percentage = dto.Percentage,
            SelectedDeductionComponentId = dto.SelectedDeductionComponentId,
            VisibleInPayslip = dto.VisibleInPayslip,
            CustomComponent = dto.SelectedDeductionComponentId.HasValue &&
                              !string.IsNullOrWhiteSpace(dto.SelectedDeductionComponentName)
                ? new CustomComponentDto
                {
                    Id = dto.SelectedDeductionComponentId.Value,
                    ComponentName = dto.SelectedDeductionComponentName ?? string.Empty,
                    ComponentOf = dto.SelectedDeductionComponentSource ?? dto.DependOn.ToString().ToUpperInvariant(),
                    Description = dto.SelectedDeductionComponentDescription,
                    VisibleInPayslip = dto.SelectedDeductionComponentVisibleInPayslip ?? dto.VisibleInPayslip
                }
                : null
        };
    }

    private static DeductionComponentType ParseDeductionType(string deductionType)
    {
        var normalized = (deductionType ?? string.Empty).Trim().ToUpperInvariant();
        return normalized switch
        {
            "FIXED" => DeductionComponentType.Fixed,
            "VARIABLE" => DeductionComponentType.Variable,
            _ => throw CreateValidationException(
                "deductionType",
                $"deductionType must be FIXED or VARIABLE, got: '{deductionType}'.")
        };
    }
}
