import type { Language } from "../i18n/language";
import axios from "axios";
import axiosClient from "./axiosClient";

type LoginRequest = {
  email: string;
  password: string;
};

type RegisterRequest = {
  preferredLanguage?: Language;
  firstName: string;
  lastName: string;
  userName:string;
  email: string;
  password: string;
  acceptTerms: boolean;
  termsVersion: string;
  acceptPrivacyNotice: boolean;
  privacyNoticeVersion: string;
};

type LoginResponse = {
  data: {
    accessToken: {
      token: string;
      expiration: string;
    };
    refreshToken: string;
  };
  success: boolean;
  message: string;
};

type VerifyEmailRequest = {
  email: string;
  code: string;
};

type ResendVerificationRequest = {
  email: string;
};

type RefreshTokenRequest = {
  refreshToken: string;
};

type RefreshTokenResponse = {
  data: {
    accessToken: string;
    accessTokenExpiration: string;
    refreshToken: string;
  };
  success: boolean;
  message: string | null;
};

type ForgotPasswordRequest = {
  email: string;
};

type VerifyPasswordResetCodeRequest = {
  email: string;
  code: string;
};

type PasswordResetToken = {
  resetToken: string;
  expiresAt: string;
};

type VerifyPasswordResetCodeResponse = {
  data: PasswordResetToken;
  success: boolean;
  message: string;
};

type ResetPasswordRequest = {
  resetToken: string;
  newPassword: string;
  confirmNewPassword: string;
};

type ChangePasswordRequest = {
  currentPassword: string;
  newPassword: string;
  confirmNewPassword: string;
};

type ResultResponse = {
  success: boolean;
  message: string;
};

type RegisterResponse = {
  success?: boolean;
  message: string;
};

async function refreshToken(
  data: RefreshTokenRequest = { refreshToken: "" }
): Promise<RefreshTokenResponse> {
  const response = await axiosClient.post("/Auth/refresh-token", data, { withCredentials: true });
  return response.data;
}

async function login(data: LoginRequest): Promise<LoginResponse> {
  const response = await axiosClient.post("/Auth/login", data, { withCredentials: true });
  return response.data;
}

export async function revokeSession(refreshToken?: string | null): Promise<void> {
  await axios.post(
    `${import.meta.env.VITE_API_BASE_URL}/Auth/logout`,
    refreshToken ? { refreshToken } : {},
    { withCredentials: true, timeout: 10_000 }
  );
}

export async function getProfile(signal: AbortSignal): Promise<{ username: string; preferredLanguage?: Language | null }> {
  const response = await axiosClient.get("/Auth/profile", { signal });
  return response.data;
}

export async function updatePreferredLanguage(preferredLanguage: Language): Promise<{ preferredLanguage: Language }> {
  const response = await axiosClient.put("/Auth/profile/language", { preferredLanguage });
  return response.data;
}

async function register(data: RegisterRequest): Promise<RegisterResponse> {
  const response = await axiosClient.post("/Auth/register", data);
  return response.data;
}


async function verifyEmail(data: VerifyEmailRequest) {
  const response = await axiosClient.post("/Auth/verify-email", data);
  return response.data;
}

async function resendVerification(
  data: ResendVerificationRequest
): Promise<ResultResponse> {
  const response = await axiosClient.post("/Auth/resend-verification", data);
  return response.data;
}

async function forgotPassword(
  data: ForgotPasswordRequest
): Promise<ResultResponse> {
  const response = await axiosClient.post("/Auth/forgot-password", data);
  return response.data;
}

async function verifyPasswordResetCode(
  data: VerifyPasswordResetCodeRequest
): Promise<VerifyPasswordResetCodeResponse> {
  const response = await axiosClient.post(
    "/Auth/verify-password-reset-code",
    data
  );
  return response.data;
}

async function resetPassword(
  data: ResetPasswordRequest
): Promise<ResultResponse> {
  const response = await axiosClient.post("/Auth/reset-password", data);
  return response.data;
}

async function changePassword(
  data: ChangePasswordRequest
): Promise<ResultResponse> {
  const response = await axiosClient.post("/Auth/change-password", data);
  return response.data;
}

export {
  login,
  register,
  verifyEmail,
  resendVerification,
  refreshToken,
  forgotPassword,
  verifyPasswordResetCode,
  resetPassword,
  changePassword,
};
