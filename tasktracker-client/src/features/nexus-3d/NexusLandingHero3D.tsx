import { lazy, memo, Suspense, useId, useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { NexusErrorBoundary } from "./webglSupport";

export type SampleTrack = { state: "complete" | "active" | "review"; checks: readonly boolean[] };

const LazyLandingCanvas = lazy(() => import("./NexusLandingHeroCanvas"));

// Batch the static field into five paths so it stays cheap on low-power devices.
const stars = Array.from({ length: 5 }, (_, layer) => {
  const random = (v: number) => Math.abs(Math.sin(v * 456.23) * 2353.398) % 1;
  const dots = Array.from({ length: 140 - layer * 28 }, (_, i) => {
    const key = layer * 149 + i;
    return `M${(random(key)*1000).toFixed(1)} ${(random(key+920)*1000).toFixed(1)}h.01`;
  }).join("");
  return <path key={layer} d={dots} stroke="currentColor" strokeOpacity={.5 + .08*layer}
    strokeLinecap="round" strokeWidth={.5 + .44*layer} />;
});

const OrbitFallback = memo(function OrbitFallback() {
  const id = useId();
  return (
    <svg className="orbit-fallback" viewBox="-500 -500 1000 1000" aria-hidden="true">
      <defs>
        <radialGradient id={id} cx=".25" cy=".02" r=".98">
          <stop stopColor="#e8ffff" />
          <stop offset=".24" stopColor="#55d7f1" />
          <stop offset=".66" stopColor="#27508f" />
          <stop offset=".89" stopColor="#101630" />
          <stop offset="1" stopColor="#090d20" />
        </radialGradient>
        <clipPath id={id + "edge"}><circle r="207" /></clipPath>
      </defs>
      <g transform="rotate(-24)" fill="none">
        <ellipse rx="255" ry="245" stroke="#c1fb68" strokeOpacity=".46" />
        <ellipse rx="322" ry="200" stroke="#bca0ff" strokeOpacity=".52" transform="rotate(71)" />
        {[251,260,280,300,309,334,367,410].map(r => (
          <ellipse key={r} rx={r} ry={r*.3} strokeWidth={r===300 ? 6 : 1} stroke="#95e1ff" opacity=".55" />
        ))}
        <circle r="207" fill={`url(#${id})`} stroke="#9dd6ff" />
        <g clipPath={`url(#${id}edge)`}>
          {Array.from({ length: 165 }, (_, i) =>
            <path key={i} d={`M -220 0 Q -53 ${33+Math.sin(i)*7} 220 -4`}
              transform={`translate(0 ${-215+i*2.62})`} strokeWidth={.65+Math.sin(i*4.2)**2*3}
              stroke={i%2 ? "#141c59" : "#d4ffff"} strokeOpacity=".09" />
          )}
        </g>
        {[251,260,280,300,309,334,367,410].map(r => (
          <path key={r} d={`M${-r},0 A${r},${r*.3} 0 0 0 ${r},0`} strokeWidth={r===300 ? 6 : 1} stroke="#b9efff" opacity=".65" />
        ))}
      </g>
    </svg>
  );
});

export default function NexusLandingHero3D({ active = -1, paused = false, tracks, children }: {
  active?: number;
  paused?: boolean;
  tracks?: readonly SampleTrack[];
  children?: ReactNode;
}) {
  const host = useRef<HTMLDivElement>(null);
  const [visible, setVisible] = useState(false);

  useEffect(() => {
    if (!window.IntersectionObserver || !window.ResizeObserver) return;
    // Keep the mobile auth route free of WebGL downloads and contexts.
    const observer = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) return;
      setVisible(true);
      observer.disconnect();
    });
    observer.observe(host.current!);
    return () => observer.disconnect();
  }, []);
  return (
    <div className="orbit-planet" ref={host}>
      <svg className="orbit-stars" viewBox="0 0 1000 1000" fill="currentColor" aria-hidden="true">
        {stars}
        {[ [328,289], [659,267], [754,597], [385,764], [247,492] ].map(([x,y]) => (
          <path key={x} transform={`translate(${x},${y})`} d="M0 -8L.9 -.9L6 0L.9 .9L0 8L-.9 .9L-6 0L-.9 -.9Z" />
        ))}
      </svg>
      <OrbitFallback />
      <NexusErrorBoundary fallback={null}>
        <Suspense fallback={null}>
          {visible && <LazyLandingCanvas active={active} paused={paused} tracks={tracks}/>}
        </Suspense>
      </NexusErrorBoundary>
      {children}
    </div>
  );
}
