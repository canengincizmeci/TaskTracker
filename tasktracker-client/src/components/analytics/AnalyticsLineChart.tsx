import type { AnalyticsTimeSeriesPoint } from "../../api/privacyService";

type Props = {
  title: string;
  points: AnalyticsTimeSeriesPoint[];
  emptyText: string;
};

export default function AnalyticsLineChart({ title, points, emptyText }: Props) {
  if (points.length === 0) {
    return (
      <div className="analytics-chart-card">
        <h3>{title}</h3>
        <p className="privacy-meta-line">{emptyText}</p>
      </div>
    );
  }

  const width = 560;
  const height = 160;
  const padX = 28;
  const padY = 18;
  const maxVal = Math.max(1, ...points.map((p) => p.count));
  const stepX = points.length > 1 ? (width - padX * 2) / (points.length - 1) : 0;

  const coords = points.map((p, i) => {
    const x = points.length === 1 ? width / 2 : padX + i * stepX;
    const y = height - padY - ((p.count / maxVal) * (height - padY * 2));
    return { x, y, ...p };
  });

  const polyline = coords.map((c) => `${c.x.toFixed(1)},${c.y.toFixed(1)}`).join(" ");

  return (
    <div className="analytics-chart-card">
      <div className="analytics-chart-header">
        <h3>{title}</h3>
        <span className="privacy-meta-line">max: {maxVal}</span>
      </div>
      <svg
        className="analytics-line-svg"
        viewBox={`0 0 ${width} ${height}`}
        role="img"
        aria-label={title}
      >
        <line x1={padX} y1={height - padY} x2={width - padX} y2={height - padY} className="analytics-axis" />
        <polyline fill="none" stroke="currentColor" strokeWidth="2.5" points={polyline} className="analytics-line-stroke" />
        {coords.map((c) => (
          <g key={c.date}>
            <circle cx={c.x} cy={c.y} r="3.5" className="analytics-line-dot" />
            <title>{`${c.date}: ${c.count}`}</title>
          </g>
        ))}
      </svg>
      <div className="analytics-chart-xaxis">
        <span>{points[0].date}</span>
        {points.length > 1 && <span>{points[points.length - 1].date}</span>}
      </div>
    </div>
  );
}
