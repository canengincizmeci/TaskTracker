import { useContext, useEffect, useRef, useState } from "react";
import { useLocation } from "react-router-dom";
import { AuthContext } from "../context/authContextValue";
import { getProductAnalyticsConsentStatus } from "../api/privacyService";
import { getAccessToken } from "../utils/authStorage";
import { getSessionIdFromToken } from "../utils/jwtHelper";
import {
  flushProductAnalyticsKeepalive,
  measureInitialNavigationPerformance,
  setProductAnalyticsConsent,
  setProductAnalyticsSessionId,
  trackClientError,
  trackNavigationSource,
  trackPageExit,
  trackPagePerformance,
  trackPageView,
  trackRouteTransition,
  trackSessionDuration,
} from "../analytics/productAnalytics";

export default function RouteAnalyticsTracker() {
  const auth = useContext(AuthContext);
  const isAuthenticated = Boolean(auth?.isAuthenticated);
  const authToken = auth?.token ?? null;
  const location = useLocation();
  const [consentedToken, setConsentedToken] = useState<string | null>(null);
  const consentReady = isAuthenticated && authToken !== null && consentedToken === authToken;
  const prevRouteRef = useRef<string | undefined>(undefined);
  const routeEnteredAtRef = useRef<number>(0);
  const sessionStartedAtRef = useRef<number>(0);
  const perfSentRef = useRef<boolean>(false);

  useEffect(() => {
    if (!isAuthenticated) {
      setProductAnalyticsConsent(false);
      perfSentRef.current = false;
      prevRouteRef.current = undefined;
      return;
    }
    let active = true;
    sessionStartedAtRef.current = Date.now();
    if (authToken) {
      setProductAnalyticsSessionId(getSessionIdFromToken(authToken));
    }
    getProductAnalyticsConsentStatus()
      .then((res) => {
        if (!active) return;
        setProductAnalyticsConsent(res.granted);
        setConsentedToken(res.granted ? authToken : null);
      })
      .catch(() => {
        if (active) setConsentedToken(null);
      });
    return () => {
      active = false;
    };
  }, [isAuthenticated, authToken]);

  useEffect(() => {
    if (!isAuthenticated || !consentReady || perfSentRef.current || typeof window === "undefined") {
      return;
    }

    let cancelled = false;
    let timerId: ReturnType<typeof setTimeout> | null = null;
    const currentPath = location.pathname;

    const emitInitial = () => {
      if (cancelled || perfSentRef.current) return;
      const metrics = measureInitialNavigationPerformance();
      if (!metrics) return;
      perfSentRef.current = true;
      trackPagePerformance(currentPath, metrics.loadTimeMs, metrics.ttfbMs, "initial_load");
    };

    const scheduleEmit = () => {
      timerId = setTimeout(emitInitial, 0);
    };

    if (typeof document !== "undefined" && document.readyState === "complete") {
      scheduleEmit();
    } else {
      window.addEventListener("load", scheduleEmit, { once: true });
    }

    return () => {
      cancelled = true;
      if (timerId !== null) clearTimeout(timerId);
      window.removeEventListener("load", scheduleEmit);
    };
  }, [isAuthenticated, consentReady, location.pathname]);

  useEffect(() => {
    if (!isAuthenticated) return;
    const now = Date.now();
    const prev = prevRouteRef.current;
    let rafOne: number | null = null;
    let rafTwo: number | null = null;
    let fallbackTimer: ReturnType<typeof setTimeout> | null = null;

    if (prev && prev !== location.pathname) {
      const elapsed = routeEnteredAtRef.current > 0 ? now - routeEnteredAtRef.current : 0;
      trackPageExit(prev, elapsed);
      trackRouteTransition(location.pathname, prev, "spa_link");
      trackNavigationSource(location.pathname, "spa_link");

      if (consentReady && typeof performance !== "undefined" && typeof performance.now === "function") {
        const navStart = performance.now();
        const targetPath = location.pathname;
        const recordSpaPerf = () => {
          const renderDuration = Math.max(1, Math.round(performance.now() - navStart));
          trackPagePerformance(targetPath, renderDuration, undefined, "spa_link");
        };
        if (typeof requestAnimationFrame === "function") {
          rafOne = requestAnimationFrame(() => {
            rafTwo = requestAnimationFrame(recordSpaPerf);
          });
        } else {
          fallbackTimer = setTimeout(recordSpaPerf, 0);
        }
      }
    } else if (!prev) {
      trackNavigationSource(location.pathname, "direct_or_login");
    }

    trackPageView(location.pathname, prev);
    prevRouteRef.current = location.pathname;
    routeEnteredAtRef.current = now;

    return () => {
      if (rafOne !== null && typeof cancelAnimationFrame === "function") cancelAnimationFrame(rafOne);
      if (rafTwo !== null && typeof cancelAnimationFrame === "function") cancelAnimationFrame(rafTwo);
      if (fallbackTimer !== null) clearTimeout(fallbackTimer);
    };
  }, [isAuthenticated, consentReady, location.pathname]);

  useEffect(() => {
    if (!isAuthenticated || typeof window === "undefined") return;
    const onError = () => trackClientError("uncaught_error", window.location.pathname);
    const onRejection = () => trackClientError("unhandled_rejection", window.location.pathname);
    const onPageHide = () => {
      if (sessionStartedAtRef.current > 0) {
        trackSessionDuration(Date.now() - sessionStartedAtRef.current);
      }
      if (prevRouteRef.current && routeEnteredAtRef.current > 0) {
        trackPageExit(prevRouteRef.current, Date.now() - routeEnteredAtRef.current);
      }
      flushProductAnalyticsKeepalive(getAccessToken());
    };

    window.addEventListener("error", onError);
    window.addEventListener("unhandledrejection", onRejection);
    window.addEventListener("pagehide", onPageHide);
    return () => {
      window.removeEventListener("error", onError);
      window.removeEventListener("unhandledrejection", onRejection);
      window.removeEventListener("pagehide", onPageHide);
    };
  }, [isAuthenticated]);

  return null;
}
