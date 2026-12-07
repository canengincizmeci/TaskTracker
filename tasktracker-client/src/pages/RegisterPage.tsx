import { useUiText } from "../i18n/uiText";
import { useLocale, useTranslation } from "../i18n/localeContext";
import { useRef, useState } from "react";
import { Link, useNavigate } from "react-router-dom";
import { register } from "../api/authService";
import { errorMessage } from "../api/errorMessage";
import AuthLayout from "../components/AuthLayout";
import CharacterCount from "../components/CharacterCount";
import { normalizeText, textCapacityIssue, validText } from "../validation/text";
import { validationContract } from "../validation/contract.generated";

function RegisterPage() {
  const ui = useUiText();
  const navigate = useNavigate();
  const { language } = useLocale();
  const validation = useTranslation("validation");
  const [firstName, setFirstName] = useState("");
  const [lastName, setLastName] = useState("");
  const [userName, setUserName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [acceptTerms, setAcceptTerms] = useState(false);
  const [acceptPrivacyNotice, setAcceptPrivacyNotice] = useState(false);
  const [showTermsPreview, setShowTermsPreview] = useState(false);
  const [showPrivacyPreview, setShowPrivacyPreview] = useState(false);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const submitting = useRef(false);

  const handleRegister = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (submitting.current) return;
    if (!validText(firstName, "name") || !validText(lastName, "name")) {
      const issue = textCapacityIssue(firstName, "name") ?? textCapacityIssue(lastName, "name") ?? "nameRequired";
      setError(validation(issue, { max: validationContract.fields.name.max }));
      return;
    }
    if (!validText(email, "email") || !validText(userName, "username")) {
      const field = !validText(email, "email") ? "email" : "username";
      const issue = textCapacityIssue(field === "email" ? email : userName, field);
      setError(issue ? validation(issue, { max: validationContract.fields[field].max }) : validation("required"));
      return;
    }
    if (password.length < 12 || password.length > 128) {
      setError(ui("auth.passwordLimit"));
      return;
    }
    if (!acceptTerms) {
      setError(ui("auth.termsRequired"));
      return;
    }
    if (!acceptPrivacyNotice) {
      setError(ui("auth.privacyRequired"));
      return;
    }
    submitting.current = true;
    try {
      setLoading(true);
      setError("");
      const submittedEmail = normalizeText(email);
      const response = await register({
        preferredLanguage: language,
        firstName: normalizeText(firstName),
        lastName: normalizeText(lastName),
        email: submittedEmail,
        userName: normalizeText(userName),
        password,
        acceptTerms,
        termsVersion: "terms-1.0",
        acceptPrivacyNotice,
        privacyNoticeVersion: "privacy-1.0",
      });
      navigate("/verify-email", {
        replace: true,
        state: {
          email: submittedEmail,
          registrationMessage: response.message,
        },
      });
    } catch (requestError: unknown) {
      setError(errorMessage(requestError, ui("auth.registrationFailed")));
    } finally {
      submitting.current = false;
      setLoading(false);
    }
  };

  return (
    <AuthLayout
      eyebrow={ui("auth.create")}
      title={ui("auth.start")}
      description={ui("auth.registerSummary")}
      footer={
        <p>
          {ui("auth.existing")} <Link to="/login">{ui("auth.signIn")}</Link>
        </p>
      }
    >
      <form onSubmit={handleRegister} className="auth-form" aria-busy={loading}>
        <div className="form-grid-two">
          <div className="form-group">
            <label htmlFor="register-first-name">{ui("auth.firstName")}</label>
            <CharacterCount field="name" value={firstName}>
              <input
                id="register-first-name"
                value={firstName}
                onChange={(event) => setFirstName(event.target.value)}
                placeholder={ui("auth.firstName")}
                autoComplete="given-name"
                disabled={loading}
                required
              />
            </CharacterCount>
          </div>
          <div className="form-group">
            <label htmlFor="register-last-name">{ui("auth.lastName")}</label>
            <CharacterCount field="name" value={lastName}>
              <input
                id="register-last-name"
                value={lastName}
                onChange={(event) => setLastName(event.target.value)}
                placeholder={ui("auth.lastName")}
                autoComplete="family-name"
                disabled={loading}
                required
              />
            </CharacterCount>
          </div>
        </div>
        <div className="form-group">
          <label htmlFor="register-username">{ui("auth.username")}</label>
          <CharacterCount field="username" value={userName}>
            <input
              id="register-username"
              value={userName}
              onChange={(event) => setUserName(event.target.value)}
              placeholder={ui("auth.chooseUsername")}
              autoComplete="username"
              disabled={loading}
              required
            />
          </CharacterCount>
          <p className="public-auth-field-hint">{ui("auth.usernameHint")}</p>
        </div>
        <div className="form-group">
          <label htmlFor="register-email">{ui("auth.email")}</label>
          <input
            id="register-email"
            value={email}
            onChange={(event) => setEmail(event.target.value)}
            placeholder="you@example.com"
            type="email"
            autoComplete="email"
            disabled={loading}
            required
          />
        </div>
        <div className="form-group">
          <label htmlFor="register-password">{ui("auth.password")}</label>
          <input
            id="register-password"
            value={password}
            onChange={(event) => setPassword(event.target.value)}
            placeholder={ui("auth.choosePassword")}
            type="password"
            autoComplete="new-password"
            minLength={12}
            maxLength={128}
            disabled={loading}
            aria-describedby="register-password-hint"
            required
          />
          <p className="public-auth-field-hint" id="register-password-hint">
            {ui("auth.passwordHint")}
          </p>
        </div>

        <div className="register-policy-group">
          <div className="register-policy-item">
            <label className="register-policy-checkbox" htmlFor="register-accept-terms">
              <input
                id="register-accept-terms"
                type="checkbox"
                checked={acceptTerms}
                onChange={(event) => setAcceptTerms(event.target.checked)}
                disabled={loading}
                required
              />
              <span>{ui("auth.acceptTermsLabel")}</span>
            </label>
            <button
              type="button"
              className="register-policy-toggle"
              aria-expanded={showTermsPreview}
              aria-controls="register-terms-preview"
              onClick={() => setShowTermsPreview((prev) => !prev)}
            >
              {showTermsPreview ? ui("auth.hideTermsSummary") : ui("auth.viewTermsSummary")}
            </button>
            {showTermsPreview && (
              <div id="register-terms-preview" className="register-policy-preview">
                <p className="register-policy-preview__badge">{ui("auth.draftPolicyNotice")}</p>
                <p>{ui("auth.termsDraftSummary")}</p>
              </div>
            )}
          </div>

          <div className="register-policy-item">
            <label className="register-policy-checkbox" htmlFor="register-accept-privacy">
              <input
                id="register-accept-privacy"
                type="checkbox"
                checked={acceptPrivacyNotice}
                onChange={(event) => setAcceptPrivacyNotice(event.target.checked)}
                disabled={loading}
                required
              />
              <span>{ui("auth.acceptPrivacyLabel")}</span>
            </label>
            <button
              type="button"
              className="register-policy-toggle"
              aria-expanded={showPrivacyPreview}
              aria-controls="register-privacy-preview"
              onClick={() => setShowPrivacyPreview((prev) => !prev)}
            >
              {showPrivacyPreview ? ui("auth.hidePrivacySummary") : ui("auth.viewPrivacySummary")}
            </button>
            {showPrivacyPreview && (
              <div id="register-privacy-preview" className="register-policy-preview">
                <p className="register-policy-preview__badge">{ui("auth.draftPolicyNotice")}</p>
                <p>{ui("auth.privacyDraftSummary")}</p>
              </div>
            )}
          </div>

          <p className="public-auth-field-hint">{ui("auth.registrationNoMlNote")}</p>
        </div>

        {error && (
          <p className="error-message" role="alert">
            {error}
          </p>
        )}
        <button className="primary-button" type="submit" disabled={loading}>
          {loading ? ui("auth.creating") : ui("auth.create")}
        </button>
      </form>
    </AuthLayout>
  );
}

export default RegisterPage;
