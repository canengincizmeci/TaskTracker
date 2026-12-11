import { Suspense, lazy, useMemo } from "react";
import { useTheme } from "../../utils/theme";
import { NexusErrorBoundary, detectWebGLSupport, prefersReducedMotion } from "./webglSupport";
import "../../styles/nexus-3d.css";

const LazyAmbientCanvas = lazy(() => import("./NexusAmbientCanvas"));

export default function NexusAmbientBackdrop({ mood = 0 }: { mood?: number }) {
  const { theme } = useTheme();
  const isDark = theme === "dark";
  const canWebGL = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);

  if (!canWebGL) {
    return <div className="nx-ambient nx-ambient--css" aria-hidden="true" />;
  }

  return (
    <div className="nx-ambient" aria-hidden="true">
      <NexusErrorBoundary fallback={<div className="nx-ambient nx-ambient--css" />}>
        <Suspense fallback={<div className="nx-ambient nx-ambient--css" />}>
          <LazyAmbientCanvas isDark={isDark} mood={mood} reduced={reduced} />
        </Suspense>
      </NexusErrorBoundary>
    </div>
  );
}
