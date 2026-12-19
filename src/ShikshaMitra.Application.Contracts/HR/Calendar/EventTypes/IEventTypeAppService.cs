using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentValidation;
using Volo.Abp.Application.Dtos;
using Volo.Abp.Application.Services;

namespace ShikshaMitra.HR.Calendar.EventTypes;

public interface IEventTypeAppService : ICrudAppService<EventTypeDto, Guid, PagedAndSortedResultRequestDto, CreateUpdateEventTypeDto>
{
    Task<PagedResultDto<EventTypeDto>> GetListByNameAsync(GetEventTypeListRequestDto input);

    Task<List<EventTypeDto>> GetAllEventTypesAsync();
}

public class GetEventTypeListRequestDto : PagedAndSortedResultRequestDto
{
    public string? Search { get; set; }
    public bool ActiveOnly { get; set; }

    public GetEventTypeListRequestDto()
    {
        MaxResultCount = 20;
    }
}

public class GetEventTypeListRequestDtoValidator : AbstractValidator<GetEventTypeListRequestDto>
{
	public GetEventTypeListRequestDtoValidator()
	{
		RuleFor(x => x.Search)
			.MaximumLength(256)
			.When(x => x.Search != null);
	}
}
