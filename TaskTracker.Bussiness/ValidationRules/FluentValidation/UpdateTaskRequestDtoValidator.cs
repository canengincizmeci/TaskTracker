using FluentValidation;
using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Entities.DTOs;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation
{
    public class UpdateTaskRequestDtoValidator : AbstractValidator<UpdateTaskRequestDto>
    {
        public UpdateTaskRequestDtoValidator()
        {
            RuleFor(x => x.Id).GreaterThan(0);

            RuleFor(x => (string?)x.Title).PersistedText(RequestText.TaskTitleMax, RequestText.TaskTitleMin);

            RuleFor(x => (string?)x.Description).PersistedText(RequestText.TaskDescriptionMax, RequestText.TaskDescriptionMin);

            RuleFor(x => (string?)x.Category).PersistedText(RequestText.TaskCategoryMax, 1);
            RuleFor(x => x.Version).GreaterThanOrEqualTo(0).WithErrorCode("version_required");
            RuleFor(x => x.UtcOffsetMinutes).InclusiveBetween(TaskCalendar.MinOffsetMinutes, TaskCalendar.MaxOffsetMinutes);

            RuleFor(x => x.Priority).IsInEnum();

        }
    }
}
