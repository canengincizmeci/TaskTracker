import { useUiText } from "../i18n/uiText";
import { Link } from "react-router-dom";
import type { Task } from "../types/task";
import { taskPriorityLabel, useTaskStatusLabel } from "../utils/taskDisplay";

type TaskCardProps = {
  task: Task;
};

function TaskCard({ task }: TaskCardProps) {
  const ui = useUiText();
  const taskStatusLabel = useTaskStatusLabel();
  return (
    <article className="task-row">
      <div className="task-row-main">
        <div className="task-row-top">
          <span className="task-category">{task.category}</span>
          <span className={`task-status status-${task.status.toLowerCase().replaceAll(" ", "-")}`}>
            {taskStatusLabel(task.status)}
          </span>
        </div>

        <h3>{task.title}</h3>

        <p>
          {task.description.length > 150
            ? `${task.description.substring(0, 150)}...`
            : task.description}
        </p>
      </div>

      <div className="task-row-side">
        <span className={`priority-pill priority-${task.priority.toLowerCase()}`}>
          {taskPriorityLabel(task.priority, ui)}
        </span>

        <Link to={`/tasks/task-detail/${task.id}`} className="details-link">{ui("common.details")}        </Link>
      </div>
    </article>
  );
}

export default TaskCard;
