import { useUiText } from "../i18n/uiText";
import { Link, Navigate, useLocation } from "react-router-dom";
import { getAccessToken, clearAuthTokens } from "../utils/authStorage";
import { getRolesFromToken, isTokenExpired } from "../utils/jwtHelper";

type ProtectedRouteProps = {
  children: React.ReactNode;
  requiredRole?: "Admin" | "User";
};

function ProtectedRoute({ children, requiredRole }: ProtectedRouteProps) {
  const ui = useUiText();
  const location = useLocation();
  const token = getAccessToken();

  const redirectPath = `${location.pathname}${location.search}`;

  if (!token) {
    return (
      <Navigate
        to={`/login?redirect=${encodeURIComponent(redirectPath)}`}
        replace
      />
    );
  }

  if (isTokenExpired(token)) {
    clearAuthTokens();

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
