import { Navigate } from "react-router-dom";
import LoadingSpinner from "../components/LoadingSpinner";
import { useAuthState } from "../context/authContextValue";
import { getRoleFromToken, isTokenExpired } from "../utils/jwtHelper";

type GuestRouteProps = {
  children: React.ReactNode;
};

function GuestRoute({ children }: GuestRouteProps) {
  const { token, isRestoring } = useAuthState();

  if (isRestoring) {
    return <LoadingSpinner />;
  }

  if (!token || isTokenExpired(token)) {
    return <>{children}</>;
  }

  const destination =
    getRoleFromToken(token) === "Admin"
      ? "/admin-dashboard"
      : "/dashboard";

  return <Navigate to={destination} replace />;
}

export default GuestRoute;
