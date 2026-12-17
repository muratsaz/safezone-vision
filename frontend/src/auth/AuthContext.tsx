import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import { authApi } from '../api/endpoints';
import {
  clearAuthSession,
  getAccessToken,
  getRefreshToken,
  getStoredUserProfile,
  notifyLogoutCleanup,
  registerSessionExpiredListener,
  setAuthSession,
  setStoredUserProfile,
} from '../api/httpClient';
import type { RoleName, UserProfileDto } from '../types/api';

interface AuthContextValue {
  user: UserProfileDto | null;
  isAuthenticated: boolean;
  isLoading: boolean;
  isAdmin: boolean;
  isSafetyOfficer: boolean;
  isViewer: boolean;
  canReviewViolations: boolean;
  canExportReports: boolean;
  hasRole: (role: RoleName) => boolean;
  hasAnyRole: (roles: RoleName[]) => boolean;
  login: (email: string, password: string) => Promise<void>;
  logout: () => Promise<void>;
}

const AuthContext = createContext<AuthContextValue | null>(null);

export const AuthProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [user, setUser] = useState<UserProfileDto | null>(() => getStoredUserProfile());
  const [isLoading, setIsLoading] = useState<boolean>(() => Boolean(getAccessToken()));

  useEffect(() => {
    const unsubscribe = registerSessionExpiredListener(() => {
      setUser(null);
      setIsLoading(false);
    });
    return unsubscribe;
  }, []);

  useEffect(() => {
    const token = getAccessToken();
    if (!token) {
      setIsLoading(false);
      return;
    }

    let active = true;
    authApi
      .me()
      .then((profile) => {
        if (!active) return;
        setUser(profile);
        setStoredUserProfile(profile);
      })
      .catch(() => {
        if (!active) return;
        clearAuthSession();
        setUser(null);
      })
      .finally(() => {
        if (active) setIsLoading(false);
      });

    return () => {
      active = false;
    };
  }, []);

  const login = useCallback(async (email: string, password: string) => {
    const response = await authApi.login(email, password);
    setAuthSession(response);
    setUser(response.user);
  }, []);

  const logout = useCallback(async () => {
    const refreshToken = getRefreshToken();
    // Immediately abort live MJPEG streams and disconnect SignalR
    notifyLogoutCleanup();
    try {
      if (getAccessToken()) {
        await authApi.logout(refreshToken);
      }
    } catch {
      // Ignore network/token errors during logout
    } finally {
      clearAuthSession();
      setUser(null);
    }
  }, []);

  const hasRole = useCallback(
    (role: RoleName) => Boolean(user?.roles.includes(role)),
    [user]
  );

  const hasAnyRole = useCallback(
    (roles: RoleName[]) => Boolean(user && roles.some((r) => user.roles.includes(r))),
    [user]
  );

  const value = useMemo<AuthContextValue>(() => {
    const isAdmin = hasRole('Admin');
    const isSafetyOfficer = hasRole('SafetyOfficer');
    const isViewer = hasRole('Viewer') && !isAdmin && !isSafetyOfficer;
    return {
      user,
      isAuthenticated: Boolean(user),
      isLoading,
      isAdmin,
      isSafetyOfficer,
      isViewer,
      canReviewViolations: isAdmin || isSafetyOfficer,
      canExportReports: isAdmin || isSafetyOfficer,
      hasRole,
      hasAnyRole,
      login,
      logout,
    };
  }, [user, isLoading, hasRole, hasAnyRole, login, logout]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
};

export function useAuth(): AuthContextValue {
  const ctx = useContext(AuthContext);
  if (!ctx) {
    throw new Error('useAuth must be used within AuthProvider');
  }
  return ctx;
}
