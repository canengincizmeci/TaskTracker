import type { UiKey } from "../i18n/uiText";

export function invitationStatusLabel(status: string): UiKey {
  switch (status) {
    case "Pending":
    case "Accepted":
    case "Rejected":
    case "Cancelled":
    case "Expired":
    case "Responded":
      return `invitation.${status}`;
    default:
      return "invitation.unknown";
  }
}

export function invitationPermissionLabel(permission: unknown): UiKey {
  return permission === "View" || permission === "Edit" || permission === "Manage"
    ? `permission.${permission}` : "permission.invalid";
}
