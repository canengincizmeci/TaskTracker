import { lazy, Suspense, useMemo, useRef } from "react";
import { detectWebGLSupport, NexusErrorBoundary, prefersReducedMotion } from "./webglSupport";
import "../../styles/orbit-atlas.css";

const OrbitAtlasCanvas = lazy(() => import("./OrbitAtlasCanvas"));

export type OrbitBody = {
  id: number;
  color: string;
  active: boolean;
  day?: number;
};

// A single transparent WebGL surface is shared by every visible workspace link.
// The DOM owns hit targets, tab order and fallback artwork.
export default function OrbitAtlas({ bodies }: { bodies: OrbitBody[] }) {
  const supported = useMemo(() => detectWebGLSupport(), []);
  const reduced = useMemo(() => prefersReducedMotion(), []);
  const layer = useRef<HTMLDivElement>(null);
  if (!supported || !bodies.length) return null;

  return (
    <div ref={layer} aria-hidden="true" className="orbit-atlas">
      <NexusErrorBoundary fallback={null}>
        <Suspense fallback={null}>
          <OrbitAtlasCanvas bodies={bodies} layer={layer} reduced={reduced} />
        </Suspense>
      </NexusErrorBoundary>
    </div>
  );
}
