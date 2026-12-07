export interface Notification {
  id: number;
  type: number;
  title: string;
  message: string;
  templateKey?: string | null;
  templateTaskTitle?: string | null;
  templateActorName?: string | null;
  templateRevision?: number | null;
  isRead: boolean;
  relatedEntityId?: number | null;
  redirectUrl?: string | null;
  createdAt: string;
  readAt?: string | null;
}