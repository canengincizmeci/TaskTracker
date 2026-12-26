import { lazy, Suspense, type ComponentType } from "react";
import LoadingSpinner from "../components/LoadingSpinner";
import { useUiText } from "../i18n/uiText";
import { Navigate, Routes, Route } from "react-router-dom";
import RootRoute from "./RootRoute";
import LoginRoute from "./LoginRoute";
import RegisterPage from "../pages/RegisterPage";
import VerifyEmailPage from "../pages/VerifyEmailPage";
import ProtectedRoute from "./ProtectedRoute";
import GuestRoute from "./GuestRoute";
import ForgotPasswordPage from "../pages/ForgotPasswordPage";
import VerifyPasswordResetPage from "../pages/VerifyPasswordResetPage";
import ResetPasswordPage from "../pages/ResetPasswordPage";
import NotFoundPage from "../pages/NotFoundPage";
import RouteAnalyticsTracker from "../components/RouteAnalyticsTracker";

function LoadFailure() {
  const ui = useUiText();
  return (
    <main className="page public-page">
      <h1 role="alert">{ui("common.pageLoadFailed")}</h1>
      <button type="button" className="primary-button" onClick={() => window.location.reload()}>
        {ui("common.retry")}
      </button>
    </main>
  );
}

// Only load a private screen once its route guard has allowed it to render.
// A stale chunk after an update can be recovered without losing the shell.
function loadPage(load: () => Promise<{default: ComponentType}>) {
  return lazy(() => load().catch(() => ({default: LoadFailure})));
}

const TaskDetailPage = loadPage(() => import("../pages/TaskDetailPage"));
const AdminDashboardPage = loadPage(() => import("../pages/AdminDashboardPage"));
const ProfilePage = loadPage(() => import("../pages/ProfilePage"));
const CreateTaskPage = loadPage(() => import("../pages/CreateTaskPage"));
const TaskSharePage = loadPage(() => import("../pages/TaskSharePage"));
const NotificationsPage = loadPage(() => import("../pages/NotificationsPage"));
const TaskInvitationsPage = loadPage(() => import("../pages/TaskInvitationsPage"));
const TaskInvitationDetailPage = loadPage(() => import("../pages/TaskInvitationDetailPage"));
const SecuritySettingsPage = loadPage(() => import("../pages/SecuritySettingsPage"));
const PrivacySettingsPage = loadPage(() => import("../pages/PrivacySettingsPage"));
const DashboardPage = loadPage(() => import("../pages/DashboardPage"));
const WorkspacesPage = loadPage(() => import("../pages/WorkspacesPage"));
const WorkspaceDetailPage = loadPage(() => import("../pages/WorkspaceDetailPage"));

function AppRouter() {
  return (
    <>
      <RouteAnalyticsTracker />
      <Suspense fallback={<LoadingSpinner />}>
        <Routes>
          <Route path="/" element={<RootRoute />} />

          <Route path="/login" element={<LoginRoute />} />
          <Route
            path="/register"
            element={
              <GuestRoute>
                <RegisterPage />
              </GuestRoute>
            }
          />
          <Route path="/verify-email" element={<VerifyEmailPage />} />
          <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          <Route
            path="/verify-password-reset"
            element={<VerifyPasswordResetPage />}
          />
          <Route path="/reset-password" element={<ResetPasswordPage />} />
          <Route
            path="/profile"
            element={
              <ProtectedRoute>
                <ProfilePage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/settings/security"
            element={
              <ProtectedRoute>
                <SecuritySettingsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/settings/privacy"
            element={
              <ProtectedRoute>
                <PrivacySettingsPage />
              </ProtectedRoute>
            }
          />

          <Route
            path="/admin-dashboard"
            element={
              <ProtectedRoute requiredRole="Admin">
                <AdminDashboardPage />
              </ProtectedRoute>
            }
          />

          <Route
            path="/dashboard"
            element={
              <ProtectedRoute requiredRole="User">
                <DashboardPage />
              </ProtectedRoute>
            }
          />

          <Route
            path="/tasks/create-task"
            element={
              <ProtectedRoute>
                <CreateTaskPage />
              </ProtectedRoute>
            }
          />

          <Route
            path="/tasks/user-tasks"
            element={
              <ProtectedRoute requiredRole="User">
                <Navigate to="/dashboard?scope=owned" replace />
              </ProtectedRoute>
            }
          />
          <Route path="/tasks/assigned-to-me" element={<ProtectedRoute requiredRole="User">
            <Navigate to="/dashboard?scope=assigned" replace />
          </ProtectedRoute>} />
          <Route path="/tasks/awaiting-review" element={<ProtectedRoute requiredRole="User">
            <Navigate to="/dashboard?scope=owned&status=InReview&sort=reviewAge" replace />
          </ProtectedRoute>} />
          <Route
            path="/tasks/task-detail/:taskId"
            element={
              <ProtectedRoute>
                <TaskDetailPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/tasks/task-share/:taskId"
            element={
              <ProtectedRoute>
                <TaskSharePage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/notifications"
            element={
              <ProtectedRoute>
                <NotificationsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/tasks/invitations"
            element={
              <ProtectedRoute>
                <TaskInvitationsPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/tasks/invitations/:invitationId"
            element={
              <ProtectedRoute>
                <TaskInvitationDetailPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/tasks/shared-tasks"
            element={
              <ProtectedRoute requiredRole="User">
                <Navigate to="/dashboard?scope=shared" replace />
              </ProtectedRoute>
            }
          />
          <Route
            path="/workspaces"
            element={
              <ProtectedRoute>
                <WorkspacesPage />
              </ProtectedRoute>
            }
          />
          <Route
            path="/workspaces/:workspaceId"
            element={
              <ProtectedRoute>
                <WorkspaceDetailPage />
              </ProtectedRoute>
            }
          />

          <Route path="*" element={<NotFoundPage />} />
        </Routes>
      </Suspense>
    </>
  );
}

export default AppRouter;
