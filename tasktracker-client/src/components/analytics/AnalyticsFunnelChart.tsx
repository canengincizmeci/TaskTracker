import type { AnalyticsFunnel } from "../../api/privacyService";

type Props = {
  funnel: AnalyticsFunnel;
  unavailableLabel: string;
};

export default function AnalyticsFunnelChart({ funnel, unavailableLabel }: Props) {
  const maxUsers = Math.max(1, funnel.steps[0]?.uniqueUsers ?? 0);

  return (
    <div className="analytics-chart-card">
      <div className="analytics-chart-header">
        <h3>{funnel.funnelKey.replaceAll("_", " ")}</h3>
        <span className="privacy-meta-line">{funnel.windowDays}d window</span>
      </div>
      <p className="privacy-meta-line">{funnel.populationLabel}</p>

      {!funnel.available ? (
        <p className="privacy-meta-line">{funnel.unavailableReason ?? unavailableLabel}</p>
      ) : (
        <div className="analytics-bars" style={{ marginTop: "0.75rem" }}>
          {funnel.steps.map((step) => {
            const widthPct = step.uniqueUsers === 0 ? 0 : Math.max(4, Math.round((step.uniqueUsers / maxUsers) * 100));
            const startPct = step.conversionFromStart === null ? "—" : `${(step.conversionFromStart * 100).toFixed(1)}%`;
            const prevPct = step.conversionFromPrevious === null ? "—" : `${(step.conversionFromPrevious * 100).toFixed(1)}%`;
            return (
              <div className="analytics-bar-row" key={step.stepKey}>
                <div className="analytics-bar-meta">
                  <span>{step.eventType}</span>
                  <strong>
                    {step.uniqueUsers} <small className="privacy-meta-line">(step: {prevPct} · total: {startPct})</small>
                  </strong>
                </div>
                <div className="analytics-bar-track" aria-hidden="true">
                  <div className="analytics-bar-fill analytics-bar-fill--funnel" style={{ width: `${widthPct}%` }} />
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
