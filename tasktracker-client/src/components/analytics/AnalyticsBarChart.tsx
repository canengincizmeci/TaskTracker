type BarItem = {
  label: string;
  count: number;
  subtitle?: string;
};

type Props = {
  title: string;
  items: BarItem[];
  emptyText: string;
};

export default function AnalyticsBarChart({ title, items, emptyText }: Props) {
  if (items.length === 0) {
    return (
      <div className="analytics-chart-card">
        <h3>{title}</h3>
        <p className="privacy-meta-line">{emptyText}</p>
      </div>
    );
  }

  const maxCount = Math.max(1, ...items.map((x) => x.count));

  return (
    <div className="analytics-chart-card">
      <h3>{title}</h3>
      <div className="analytics-bars">
        {items.map((item) => {
          const pct = Math.max(2, Math.round((item.count / maxCount) * 100));
          return (
            <div className="analytics-bar-row" key={item.label}>
              <div className="analytics-bar-meta">
                <span>{item.label}</span>
                <strong>
                  {item.count}
                  {item.subtitle ? <small className="privacy-meta-line"> ({item.subtitle})</small> : null}
                </strong>
              </div>
              <div className="analytics-bar-track" aria-hidden="true">
                <div className="analytics-bar-fill" style={{ width: `${pct}%` }} />
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
