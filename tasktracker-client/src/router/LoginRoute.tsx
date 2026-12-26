import { Navigate, useLocation } from "react-router-dom";
import LoadingSpinner from "../components/LoadingSpinner";
import { useAuthState } from "../context/authContextValue";
import LoginPage from "../pages/LoginPage";
import { getRoleFromToken, isTokenExpired } from "../utils/jwtHelper";
import { getSafeLoginRedirect } from "../utils/loginRedirect";

function LoginRoute() {
  const location = useLocation();
  const { token, isRestoring } = useAuthState();

  if (isRestoring) {
    return <LoadingSpinner />;
  }

  if (!token || isTokenExpired(token)) {
    return <LoginPage />;
  }

  const searchParams = new URLSearchParams(location.search);
  const redirect = getSafeLoginRedirect(searchParams.get("redirect"));
  const destination =
    redirect ??
    (getRoleFromToken(token) === "Admin"
      ? "/admin-dashboard"
      : "/dashboard");

  return <Navigate to={destination} replace />;
}

export default LoginRoute;
