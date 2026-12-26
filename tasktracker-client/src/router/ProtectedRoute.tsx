import { useUiText } from "../i18n/uiText";
import { Link, Navigate, useLocation } from "react-router-dom";
import LoadingSpinner from "../components/LoadingSpinner";
import { useAuthState } from "../context/authContextValue";
import { getRolesFromToken, isTokenExpired } from "../utils/jwtHelper";

type ProtectedRouteProps = {
  children: React.ReactNode;
  requiredRole?: "Admin" | "User";
};

function ProtectedRoute({ children, requiredRole }: ProtectedRouteProps) {
  const ui = useUiText();
  const location = useLocation();
  const { token, isRestoring } = useAuthState();

  const redirectPath = `${location.pathname}${location.search}`;

  if (isRestoring) {
    return <LoadingSpinner />;
  }

  if (!token || isTokenExpired(token)) {
    return (
      <Navigate
        to={`/login?redirect=${encodeURIComponent(redirectPath)}`}
        replace
      />
    );
  }

  if (requiredRole) {
    const roles = getRolesFromToken(token);
    if (!roles.includes(requiredRole)) {
      if (roles.includes("Admin")) return <Navigate to="/admin-dashboard" replace />;
      if (roles.includes("User")) return <Navigate to="/dashboard" replace />;
      return (
        <main className="page public-page">
          <h1>{ui("common.denied")}</h1>
          <p>{ui("common.deniedHint")}</p>
          <Link to="/profile">{ui("common.goProfile")}</Link>
        </main>
      );
    }
  }

  return <>{children}</>;
}

export default ProtectedRoute;
