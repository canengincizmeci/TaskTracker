import type { RetentionCohortRow } from "../../api/privacyService";

type Props = {
  cohorts: RetentionCohortRow[];
  labels: {
    cohortDate: string;
    cohortSize: string;
    immature: string;
    empty: string;
  };
};

function cellStyle(rate: number | null, mature: boolean): string {
  if (!mature || rate === null) return "analytics-heat-cell analytics-heat-cell--immature";
  if (rate >= 0.5) return "analytics-heat-cell analytics-heat-cell--high";
  if (rate >= 0.2) return "analytics-heat-cell analytics-heat-cell--mid";
  if (rate > 0) return "analytics-heat-cell analytics-heat-cell--low";
  return "analytics-heat-cell analytics-heat-cell--zero";
}

function formatCell(rate: number | null, mature: boolean, immatureText: string): string {
  if (!mature || rate === null) return immatureText;
  return `${(rate * 100).toFixed(1)}%`;
}

export default function AnalyticsRetentionHeatmap({ cohorts, labels }: Props) {
  if (cohorts.length === 0) {
    return <p className="privacy-meta-line">{labels.empty}</p>;
  }

  return (
    <div className="analytics-table-scroll">
      <table className="analytics-table">
        <thead>
          <tr>
            <th>{labels.cohortDate}</th>
            <th>{labels.cohortSize}</th>
            <th>D1</th>
            <th>D7</th>
            <th>D30</th>
            <th>W1</th>
            <th>W2</th>
          </tr>
        </thead>
        <tbody>
          {cohorts.map((row) => (
            <tr key={row.cohortDate}>
              <td>{row.cohortDate}</td>
              <td>{row.cohortSize}</td>
              <td className={cellStyle(row.day1Retention, row.day1Mature)}>
                {formatCell(row.day1Retention, row.day1Mature, labels.immature)}
              </td>
              <td className={cellStyle(row.day7Retention, row.day7Mature)}>
                {formatCell(row.day7Retention, row.day7Mature, labels.immature)}
              </td>
              <td className={cellStyle(row.day30Retention, row.day30Mature)}>
                {formatCell(row.day30Retention, row.day30Mature, labels.immature)}
              </td>
              <td className={cellStyle(row.week1Retention, row.day7Mature)}>
                {formatCell(row.week1Retention, row.day7Mature, labels.immature)}
              </td>
              <td className={cellStyle(row.week2Retention, row.week2Retention !== null)}>
                {formatCell(row.week2Retention, row.week2Retention !== null, labels.immature)}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
