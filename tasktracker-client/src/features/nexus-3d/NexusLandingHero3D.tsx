import { Suspense, lazy, useMemo } from "react";
import { useUiText } from "../../i18n/uiText";
import { useTheme } from "../../utils/theme";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyLandingCanvas = lazy(() => import("./NexusLandingHeroCanvas"));

export default function NexusLandingHero3D() {
  const ui = useUiText();
  const { theme } = useTheme();
  const isDark = theme === "dark";
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  const fallback = (
    <div className="nx-landing-fallback" aria-hidden="true">
      <div className="nx-landing-fallback__stack" />
    </div>
  );

  return (
    <div className="nx-landing-3d" aria-label={ui("home.productPreview")}>
      {canWebGL ? (
        <NexusErrorBoundary fallback={fallback}>
          <Suspense fallback={fallback}>
            <LazyLandingCanvas isDark={isDark} reduced={reduced} />
          </Suspense>
        </NexusErrorBoundary>
      ) : (
        fallback
      )}
      <div className="nx-landing-3d__hud">
        <strong>TaskTracker · Project Nexus</strong>
        <span>{ui("nexus.holographicView")}</span>
      </div>
    </div>
  );
}
