import { Navigate, Routes, Route } from "react-router-dom";
import RootRoute from "./RootRoute";
import TaskDetailPage from "../pages/TaskDetailPage";
import LoginRoute from "./LoginRoute";
import RegisterPage from "../pages/RegisterPage";
import VerifyEmailPage from "../pages/VerifyEmailPage";
import AdminDashboardPage from "../pages/AdminDashboardPage";
import ProfilePage from "../pages/ProfilePage";
import ProtectedRoute from "./ProtectedRoute";
import GuestRoute from "./GuestRoute";
import CreateTaskPage from "../pages/CreateTaskPage";
import TaskSharePage from "../pages/TaskSharePage";
import NotificationsPage from "../pages/NotificationsPage";
import TaskInvitationsPage from "../pages/TaskInvitationsPage";
import TaskInvitationDetailPage from "../pages/TaskInvitationDetailPage";
import ForgotPasswordPage from "../pages/ForgotPasswordPage";
import VerifyPasswordResetPage from "../pages/VerifyPasswordResetPage";
import ResetPasswordPage from "../pages/ResetPasswordPage";
import SecuritySettingsPage from "../pages/SecuritySettingsPage";
import PrivacySettingsPage from "../pages/PrivacySettingsPage";
import NotFoundPage from "../pages/NotFoundPage";
import DashboardPage from "../pages/DashboardPage";
import WorkspacesPage from "../pages/WorkspacesPage";
import WorkspaceDetailPage from "../pages/WorkspaceDetailPage";
import RouteAnalyticsTracker from "../components/RouteAnalyticsTracker";

function AppRouter() {
  return (
    <>
      <RouteAnalyticsTracker />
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
    </>
  );
}

export default AppRouter;
