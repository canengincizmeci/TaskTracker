import { useEffect, useRef, useState, type ReactNode } from "react";
import { HubConnectionState } from "@microsoft/signalr";
import toast from "react-hot-toast";
import {
  clearAuthTokens,
  getAccessToken,
  startAuthSession,
  subscribeAuthStorage,
} from "../utils/authStorage";
import {
  initCrossTabAuthSync,
  notifyCrossTabLogin,
  notifyCrossTabLogout,
  restoreAuthSession,
} from "../utils/authSession";
import { decodeJwt, getRoleFromToken, isTokenExpired } from "../utils/jwtHelper";
import { notificationHubConnection } from "../services/signalRService";
import { AuthContext, type AuthUser } from "./authContextValue";
import { revokeSession } from "../api/authService";
import { uiText } from "../i18n/uiText";
import {
  clearProductAnalyticsSession,
  flushProductAnalyticsKeepalive,
} from "../analytics/productAnalytics";

const NAME_CLAIM =
  "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name";

function getUserFromToken(token: string): AuthUser {
  const payload = decodeJwt(token);

  return {
    name: typeof payload?.[NAME_CLAIM] === "string" ? payload[NAME_CLAIM] : null,
    email: typeof payload?.email === "string" ? payload.email : null,
    role: getRoleFromToken(token),
  };
}

function getInitialValidToken(): string | null {
  const storedToken = getAccessToken();
  if (!storedToken || isTokenExpired(storedToken)) {
    return null;
  }
  return storedToken;
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [token, setToken] = useState<string | null>(getInitialValidToken);
  const [isRestoring, setIsRestoring] = useState<boolean>(() => getInitialValidToken() === null);
  const connectionOperation = useRef(Promise.resolve());

  const user = token ? getUserFromToken(token) : null;

  useEffect(() => {
    const unsubscribeStorage = subscribeAuthStorage(() => {
      const current = getAccessToken();
      setToken(current && !isTokenExpired(current) ? current : null);
    });
    const unsubscribeCrossTab = initCrossTabAuthSync();

    let active = true;
    if (getInitialValidToken() === null) {
      void restoreAuthSession()
        .then((restored) => {
          if (!active) return;
          setToken(restored && !isTokenExpired(restored) ? restored : null);
        })
        .finally(() => {
          if (active) setIsRestoring(false);
        });
    }

    return () => {
      active = false;
      unsubscribeStorage();
      unsubscribeCrossTab();
    };
  }, []);

  const loginToContext = (
    accessToken: string,
    expirationOrRefresh: string,
    maybeExpiration?: string
  ) => {
    const expiration = maybeExpiration ?? expirationOrRefresh;
    if (isTokenExpired(accessToken)) {
      clearAuthTokens();
      setToken(null);
      return;
    }

    startAuthSession(accessToken, expiration);
    notifyCrossTabLogin(accessToken, expiration);
    setIsRestoring(false);
    setToken(accessToken);
  };

  const logout = () => {
    const accessToken = getAccessToken();
    const unconfirmedSignOut = uiText("auth.signOutUnconfirmed");
    flushProductAnalyticsKeepalive(accessToken);
    clearProductAnalyticsSession();
    clearAuthTokens();
    notifyCrossTabLogout();
    setIsRestoring(false);
    setToken(null);
    void revokeSession().catch(() => {
      toast.error(unconfirmedSignOut);
    });
  };

  useEffect(() => {
    if (token) {
      connectionOperation.current = connectionOperation.current
        .then(async () => {
          if (notificationHubConnection.state === HubConnectionState.Disconnected) {
            await notificationHubConnection.start();
          }
        })
        .catch(() => {
          console.error("Failed to start notification connection.");
        });
    }

    return () => {
      connectionOperation.current = connectionOperation.current
        .then(async () => {
          if (notificationHubConnection.state !== HubConnectionState.Disconnected) {
            await notificationHubConnection.stop();
          }
        })
        .catch(() => {
          console.error("Failed to stop notification connection.");
        });
    };
  }, [token]);

  return (
    <AuthContext.Provider
      value={{
        token,
        user,
        isAuthenticated: !!token,
        isRestoring,
        loginToContext,
        logout,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
}
