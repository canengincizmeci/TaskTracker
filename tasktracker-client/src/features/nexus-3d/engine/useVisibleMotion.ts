import { useEffect, useState, type RefObject } from "react";
import { useTaskFocus } from "../../../components/focusSession";

// Only draw moving frames when the map is visible and motion is welcome.
export function useVisibleMotion(container: RefObject<HTMLElement | null>) {
  const covered = useTaskFocus()?.covered;
  const [motion, setMotion] = useState(false);
  useEffect(() => {
    if (!container.current) return;
    const preference = window.matchMedia("(prefers-reduced-motion: reduce)");
    let visible = true;
    const sync = () => setMotion(visible && !document.hidden && !preference.matches && !document.querySelector("dialog[open]"));
    const observer = typeof IntersectionObserver === "undefined" ? null : new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      sync();
    });
    observer?.observe(container.current);
    // A portal can disappear before its queued dialog close event bubbles.
    const overlays = typeof MutationObserver === "undefined" ? null : new MutationObserver(sync);
    overlays?.observe(document.body, {childList: true});
    document.addEventListener("visibilitychange", sync);
    document.addEventListener("toggle", sync, true);
    document.addEventListener("close", sync, true);
    preference.addEventListener("change", sync);
    sync();
    return () => {
      observer?.disconnect();
      overlays?.disconnect();
      document.removeEventListener("visibilitychange", sync);
      document.removeEventListener("toggle", sync, true);
      document.removeEventListener("close", sync, true);
      preference.removeEventListener("change", sync);
    };
  }, [container]);
  return motion && !covered;
}
