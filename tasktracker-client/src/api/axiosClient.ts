import { documentLanguage } from "../i18n/language";
import axios, { type InternalAxiosRequestConfig } from "axios";
import {
  clearAuthTokens,
  getAccessToken,
  getAuthGeneration,
} from "../utils/authStorage";
import { notifyCrossTabLogout, refreshAuthSession } from "../utils/authSession";
import { isTokenExpired } from "../utils/jwtHelper";

const axiosClient = axios.create({
  baseURL: import.meta.env.VITE_API_BASE_URL,
  withCredentials: true,
});

type SessionRequest = InternalAxiosRequestConfig & { authGeneration?: number; retried?: boolean };

axiosClient.interceptors.request.use(async (config: SessionRequest) => {
  const generation = getAuthGeneration();
  if (config.authGeneration !== undefined && config.authGeneration !== generation) {
    throw new axios.CanceledError("The session changed.");
  }
  config.authGeneration = generation;
  config.headers.set("Accept-Language", documentLanguage());

  let token = getAccessToken();
  if (token && isTokenExpired(token)) {
    try {
      token = await refreshAuthSession(generation);
    } catch {
      // Fall through so the 401 handler or caller handles auth failure uniformly.
      token = getAccessToken();
    }
  }

  if (token) {
    config.headers.Authorization = `Bearer ${token}`;
  }

  return config;
});

axiosClient.interceptors.response.use(
  (response) => response,
  async (error) => {
    const originalRequest = error.config as SessionRequest | undefined;
    const generation = originalRequest?.authGeneration;

    if (error.response?.status === 401 && originalRequest && !originalRequest.retried &&
        generation !== undefined && getAuthGeneration() === generation) {
      originalRequest.retried = true;

      try {
        const accessToken = getAccessToken();
        if (!accessToken || originalRequest.headers.get("Authorization") === `Bearer ${accessToken}`) {
          await refreshAuthSession(generation);
        }
        return axiosClient(originalRequest);
      } catch (refreshError) {
        if (getAuthGeneration() === generation &&
            !(axios.isAxiosError(refreshError) && refreshError.response?.status === 429)) {
          clearAuthTokens();
          notifyCrossTabLogout();
          window.location.href = "/login";
        }
        return Promise.reject(refreshError);
      }
    }

    return Promise.reject(error);
  }
);

export default axiosClient;
