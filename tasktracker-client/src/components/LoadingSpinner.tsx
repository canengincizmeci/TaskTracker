import { useUiText } from "../i18n/uiText";

type LoadingSpinnerProps = {
  text?: string;
};

function LoadingSpinner({ text }: LoadingSpinnerProps) {
  const ui = useUiText();
  return (
    <div className="loading-spinner-wrapper" role="status">
      <div className="loading-spinner"></div>
      <p>{text ?? ui("common.loading")}</p>
    </div>
  );
}

export default LoadingSpinner;
