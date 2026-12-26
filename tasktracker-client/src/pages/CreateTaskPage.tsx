import { uiText, useUiText } from "../i18n/uiText";
import { useEffect, useRef, useState } from "react";
import { useNavigate, useSearchParams } from "react-router-dom";
import toast from "react-hot-toast";

import { errorMessage } from "../api/errorMessage";
import { createTask } from "../api/taskService";
import {
  trackFeatureAbandoned,
  trackFeatureOpened,
  trackFeatureUsed,
  trackFormLifecycle,
} from "../analytics/productAnalytics";
import TaskCreationForm from "../components/TaskCreationForm";
import { ArrowLeft } from "lucide-react";
import { validDraftDay } from "../features/nexus-3d/engine/horizon";
import { localCalendarDate } from "../utils/localCalendarDate";
import type { CreateTaskRequest } from "../types/CreateTaskRequest";
import {
  createEmptyTaskCreationValue,
  type TaskCreationFormValue,
} from "../types/taskCreationForm";

function CreateTaskPage() {
  const ui = useUiText();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const [draft, setDraft] = useState<TaskCreationFormValue>(() => ({
    ...createEmptyTaskCreationValue(),
    title: searchParams.get("title") ?? "",
    dueDate: validDraftDay(searchParams.get("due"), localCalendarDate()),
  }));
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState("");
  const requestId = useRef(0);
  const createInProgress = useRef(false);
  const mounted = useRef(true);
  const formStartedRef = useRef(false);
  const formSubmittedRef = useRef(false);

  useEffect(() => {
    mounted.current = true;
    trackFeatureOpened("create_task");
    return () => {
      mounted.current = false;
      if (formStartedRef.current && !formSubmittedRef.current) {
        trackFormLifecycle("form_abandoned", "create_task");
        trackFeatureAbandoned("create_task");
      }
    };
  }, []);

  const handleDraftChange = (next: TaskCreationFormValue) => {
    if (!formStartedRef.current && (next.title.trim() || next.description.trim() || next.category.trim())) {
      formStartedRef.current = true;
      trackFormLifecycle("form_started", "create_task");
    }
    setDraft(next);
  };

  const handleSubmit = async (value: TaskCreationFormValue) => {
    if (createInProgress.current) return;
    const currentRequest = ++requestId.current;
    const isCurrent = () => mounted.current && requestId.current === currentRequest;
    const request: CreateTaskRequest = {
      title: value.title,
      description: value.description,
      category: value.category,
      priority: value.priority,
      dueDate: value.dueDate,
      mlConsentGranted: value.mlConsentGranted,
    };

    createInProgress.current = true;
    setSubmitting(true);
    setError("");

    try {
      await createTask(request);
      if (!isCurrent()) return;
      formSubmittedRef.current = true;
      trackFormLifecycle("form_submitted", "create_task");
      trackFeatureUsed("create_task");
      navigate("/dashboard?scope=owned", {
        state: {
          successMessage: uiText("feedback.taskCreate"),
          materializedTitle: request.title,
        },
      });
    } catch (reason: unknown) {
      if (!isCurrent()) return;
      const message = errorMessage(reason, uiText("feedback.taskCreateFailed"));
      setError(message);
      toast.error(message);
    } finally {
      if (isCurrent()) {
        createInProgress.current = false;
        setSubmitting(false);
      }
    }
  };

  return (
    <main className="create-task-page">
        <section className="create-task-page__card">
          <div className="create-task-page__header">
            <button type="button" disabled={submitting} className="create-task-page__back" onClick={() => navigate("/dashboard")}>
              <ArrowLeft size={15} />{ui("nav.myWork")}
            </button>
            <h1>{ui("tasks.createTitle")}</h1>
            <p>{ui("tasks.createDescription")}</p>
          </div>

          <TaskCreationForm
            idPrefix="personal-task"
            value={draft}
            onChange={handleDraftChange}
            onSubmit={handleSubmit}
            onCancel={() => navigate("/dashboard")}
            submitting={submitting}
            error={error}
            onClearError={() => setError("")}
          />
        </section>
    </main>
  );
}

export default CreateTaskPage;
