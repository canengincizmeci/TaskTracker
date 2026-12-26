import { createContext, useContext } from "react";
import { getAccessToken } from "../utils/authStorage";

export type AuthUser = {
  name: string | null;
  email: string | null;
  role: string | null;
};

export type AuthContextType = {
  token: string | null;
  user: AuthUser | null;
  isAuthenticated: boolean;
  isRestoring: boolean;
  loginToContext: (
    accessToken: string,
    expirationOrRefresh: string,
    maybeExpiration?: string
  ) => void;
  logout: () => void;
};

export const AuthContext = createContext<AuthContextType | undefined>(undefined);

export function useAuth() {
  const context = useContext(AuthContext);

  if (!context) {
    throw new Error("useAuth must be used inside AuthProvider");
  }

  return context;
}

export function useAuthState() {
  const context = useContext(AuthContext);
  if (context) {
    return { token: context.token, isRestoring: context.isRestoring };
  }
  return { token: getAccessToken(), isRestoring: false };
}
