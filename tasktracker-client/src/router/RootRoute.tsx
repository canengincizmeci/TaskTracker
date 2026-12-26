import { Navigate } from "react-router-dom";
import LoadingSpinner from "../components/LoadingSpinner";
import { useAuthState } from "../context/authContextValue";
import HomePage from "../pages/HomePage";
import { getRoleFromToken, isTokenExpired } from "../utils/jwtHelper";

function RootRoute() {
  const { token, isRestoring } = useAuthState();

  if (isRestoring) {
    return <LoadingSpinner />;
  }

  if (!token || isTokenExpired(token)) {
    return <HomePage />;
  }

  const destination =
    getRoleFromToken(token) === "Admin"
      ? "/admin-dashboard"
      : "/dashboard";

  return <Navigate to={destination} replace />;
}

export default RootRoute;
