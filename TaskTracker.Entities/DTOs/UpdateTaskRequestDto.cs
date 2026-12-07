using System;
using System.Collections.Generic;
using System.Text;
using TaskTracker.Core.Utilities.Enums;
using TaskStatus = TaskTracker.Core.Utilities.Enums.TaskStatus;

namespace TaskTracker.Entities.DTOs
{
    public class UpdateTaskRequestDto
    {
        public int Id { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public TaskPriority Priority { get; set; }
        // Workflow state is changed only by dedicated commands.
        [ExpectedVersion]
        public long Version { get; set; } = ExpectedVersionAttribute.Missing;
        public bool Activity { get; set; }
        public DateOnly? DueDate { get; set; }
        public int UtcOffsetMinutes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}

