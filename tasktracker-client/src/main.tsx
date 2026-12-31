import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { BrowserRouter } from "react-router-dom";

import "@fontsource-variable/manrope";
import "@fontsource-variable/jetbrains-mono";
import "./styles/foundations.css";
import "./styles/components.css";
import "./index.css";
import "./styles/shell.css";
import "./styles/dashboard.css";
import "./styles/task-detail.css";
import "./styles/ml-prediction.css";
import "./styles/task-creation.css";
import "./styles/inbox.css";
import "./styles/account.css";
import "./styles/auth.css";
import "./styles/home.css";
import "./styles/phase-seven.css";
import "./styles/validation.css";
import App from "./App.tsx";
import { initializeTheme } from "./utils/theme";
import { AuthProvider } from "./context/AuthContext";

import { LocaleProvider } from "./i18n/LocaleProvider";

initializeTheme();

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <BrowserRouter>
      <AuthProvider>
        <LocaleProvider><App /></LocaleProvider>
      </AuthProvider>
    </BrowserRouter>
  </StrictMode>
);
