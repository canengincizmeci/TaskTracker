import { Component, type ReactNode } from "react";

let webGL2: boolean | undefined;

export function detectWebGLSupport(): boolean {
  if (typeof window === "undefined" || typeof document === "undefined" || !window.WebGL2RenderingContext) return false;
  if (webGL2 !== undefined) return webGL2;
  try {
    // Three requires WebGL2. Release the probe instead of accumulating a
    // context per component and potentially evicting another active canvas.
    const gl = document.createElement("canvas").getContext("webgl2");
    webGL2 = !!gl;
    gl?.getExtension("WEBGL_lose_context")?.loseContext();
    return webGL2;
  } catch {
    return false;
  }
}

export function prefersReducedMotion(): boolean {
  if (typeof window === "undefined" || typeof window.matchMedia !== "function") return false;
  try {
    return window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  } catch {
    return false;
  }
}

export class NexusErrorBoundary extends Component<
  { fallback: ReactNode; children: ReactNode },
  { hasError: boolean }
> {
  state = { hasError: false };

  static getDerivedStateFromError() {
    return { hasError: true };
  }

  render() {
    if (this.state.hasError) return this.props.fallback;
    return this.props.children;
  }
}
