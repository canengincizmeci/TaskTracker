using FluentValidation;
using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Entities.DTOs;
using TaskTracker.Core.Entities.Concrete;

namespace TaskTracker.Bussiness.ValidationRules.FluentValidation
{
    public class TaskRequestCreateDtoValidator : AbstractValidator<TaskRequestCreateDto>
    {
        public TaskRequestCreateDtoValidator()
        {
            RuleFor(x => (string?)x.Title).PersistedText(RequestText.TaskTitleMax, RequestText.TaskTitleMin);

            RuleFor(x => (string?)x.Description).PersistedText(RequestText.TaskDescriptionMax, RequestText.TaskDescriptionMin);

            RuleFor(x => (string?)x.Category).PersistedText(RequestText.TaskCategoryMax, 1);

            RuleFor(x => x.Priority).IsInEnum();

            RuleFor(x => x.Status).IsInEnum();

            RuleFor(x => x.UtcOffsetMinutes).InclusiveBetween(TaskCalendar.MinOffsetMinutes, TaskCalendar.MaxOffsetMinutes);
            RuleFor(x => x.DueDate)
                .Must((task, dueDate) => dueDate is null || dueDate >= TaskCalendar.LocalDay(DateTime.UtcNow, task.UtcOffsetMinutes))
                .WithMessage("Due date must be today or later.")
                .When(x => x.UtcOffsetMinutes is >= TaskCalendar.MinOffsetMinutes and <= TaskCalendar.MaxOffsetMinutes);
            RuleFor(x => x.DueDate)
                .Must(date => date is null || date <= TaskPlanningSnapshot.LastRepresentableDueDate)
                .WithErrorCode("date_out_of_range");
        }
    }
}
