import { useEffect } from "react";
import { useThree } from "@react-three/fiber";
import { useTaskFocus } from "../../../components/focusSession";

// Leave the canvas in demand mode. Scene updates still render with motion
// disabled and off-screen panels never keep an animation loop alive.
export default function VisibleFrames({ reduced }: { reduced: boolean }) {
  const invalidate = useThree(state => state.invalidate);
  const element = useThree(state => state.gl.domElement);
  const covered = useTaskFocus()?.covered;

  useEffect(() => {
    if (reduced || covered || typeof IntersectionObserver === "undefined") return;
    let timer: number | undefined;
    let visible = false;
    const sync = () => {
      window.clearInterval(timer);
      if (visible && !document.hidden) timer = window.setInterval(invalidate, 1000 / 30);
    };
    const observer = new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      sync();
    });
    document.addEventListener("visibilitychange", sync);
    observer.observe(element);
    return () => {
      window.clearInterval(timer);
      document.removeEventListener("visibilitychange", sync);
      observer.disconnect();
    };
  }, [element, invalidate, reduced, covered]);

  return null;
}
