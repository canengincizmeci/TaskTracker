type JwtPayload = {
  email?: string;
  exp?: number;
  [key: string]: unknown;
};

const ROLE_CLAIM =
  "http://schemas.microsoft.com/ws/2008/06/identity/claims/role";

function decodeJwt(token: string): JwtPayload | null {
  try {
    const payload = token.split(".")[1];

    if (!payload) {
      return null;
    }

    const bytes = Uint8Array.from(atob(payload.replace(/-/g, "+").replace(/_/g, "/")), char => char.charCodeAt(0));
    return JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes));
  } catch {
    return null;
  }
}

function getRolesFromToken(token: string): string[] {
  const role = decodeJwt(token)?.[ROLE_CLAIM];
  if (typeof role === "string") return [role];
  return Array.isArray(role) ? role.filter((value): value is string => typeof value === "string") : [];
}

function getRoleFromToken(token: string): string | null {
  const roles = getRolesFromToken(token);
  if (roles.includes("Admin")) return "Admin";
  if (roles.includes("User")) return "User";
  return roles[0] ?? null;
}

function isTokenExpired(token: string): boolean {
  const payload = decodeJwt(token);

  if (!payload || typeof payload.exp !== "number") {
    return true;
  }

  const currentTimeInSeconds = Math.floor(Date.now() / 1000);

  return payload.exp <= currentTimeInSeconds;
}

function getSessionIdFromToken(token: string): string | null {
  const sid = decodeJwt(token)?.session_id;
  return typeof sid === "string" && sid.trim().length > 0 ? sid.trim() : null;
}

export { decodeJwt, getRoleFromToken, getRolesFromToken, getSessionIdFromToken, isTokenExpired };
