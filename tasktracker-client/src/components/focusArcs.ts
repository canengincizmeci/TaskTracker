import type { FocusBlock } from "./focusPlan";

export const focusColors = ["#c4ff73", "#55ddff", "#bc9dff", "#ffab6d", "#ff799e", "#68ffd4"];

// Leave each interactive arc a minimum angle, even for one-minute blocks.
export function planArcs(blocks: FocusBlock[]) {
  const total = blocks.reduce((sum, block) => sum + block.minutes, 0);
  const space = 1 - blocks.length * .025;
  let start = 0;
  return blocks.map((block, index) => {
    const span = .025 + space * block.minutes / total;
    const arc = {block, start, span, color: focusColors[index % focusColors.length]};
    start += span;
    return arc;
  });
}
