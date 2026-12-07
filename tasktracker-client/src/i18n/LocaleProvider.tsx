import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import { getProfile, updatePreferredLanguage } from "../api/authService";
import { useAuth } from "../context/AuthContext";
import { initialLanguage, normalizeLanguage, rememberLanguage, type Language } from "./language";
import { LocaleContext } from "./localeContext";

export function LocaleProvider({ children }: { children: ReactNode }) {
  const { token } = useAuth();
  const [local, setLocal] = useState(initialLanguage);
  const [account, setAccount] = useState<{ token: string; language: Language }>();
  const profileRequest = useRef<AbortController | undefined>(undefined);
  const currentToken = useRef(token);
  const language = account && token === account.token ? account.language : local;

  useLayoutEffect(() => {
    currentToken.current = token;
    document.documentElement.lang = language;
  }, [token, language]);

  useEffect(() => {
    if (!token) return;
    const request = new AbortController();
    profileRequest.current = request;
    void getProfile(request.signal).then(result => {
      const saved = normalizeLanguage(result.preferredLanguage);
      if (!request.signal.aborted && currentToken.current === token && saved)
        setAccount({ token, language: saved });
    }).catch(() => { /* Keep the local fallback while the profile is unavailable. */ });
    return () => request.abort();
  }, [token]);

  function setGuestLanguage(next: Language) {
    rememberLanguage(next);
    setLocal(next);
  }

  async function saveLanguage(next: Language) {
    if (!token) return;
    const saved = await updatePreferredLanguage(next);
    if (currentToken.current !== token) return;
    profileRequest.current?.abort();
    const preferred = normalizeLanguage(saved.preferredLanguage);
    if (!preferred) throw new Error("Invalid language returned by the profile API");
    setAccount({ token, language: preferred });
    setGuestLanguage(preferred);
  }

  return <LocaleContext.Provider value={{ language, setGuestLanguage, saveLanguage }}>{children}</LocaleContext.Provider>;
}

