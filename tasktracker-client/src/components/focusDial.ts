// The minute scale leaves a 60° gap for a label. Track unwrapped angles
// across the bottom seam so dragging past 90 never jumps back to 1.
export const dialAngle = (minutes:number) => (minutes/90-.5)*300;

export function dialPosition(minutes:number, radius=169) {
  const a=dialAngle(minutes)*Math.PI/180;
  return {x:300+radius*Math.sin(a),y:300-radius*Math.cos(a)};
}

export function dialMinutes(angle:number, previousAngle:number, previousMinutes:number, minimum:number) {
  const shift = angle - previousAngle;
  const turn = shift - 360*Math.round(shift/360);
  return Math.max(minimum,Math.min(90,previousMinutes+turn*.3));
}

export function minimumDuration(minutes:number, seconds:number) {
  return seconds ? Math.floor(minutes - seconds/60)+1 : 1;
}
