import type { AiSyncMeta, AiSyncStatus, AuthResponse, ProblemDetails, UserProfileDto } from '../types/api';

const ACCESS_TOKEN_KEY = 'szv_access_token';
const REFRESH_TOKEN_KEY = 'szv_refresh_token';
const USER_PROFILE_KEY = 'szv_user_profile';

export const API_BASE_URL = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/+$/, '');

export function buildApiUrl(path: string): string {
  const normalized = path.startsWith('/') ? path : `/${path}`;
  return `${API_BASE_URL}${normalized}`;
}

// In-memory cache synced with sessionStorage for fast access & tab-scoped lifecycle
let memoryAccessToken: string | null = null;
let memoryRefreshToken: string | null = null;

export function getAccessToken(): string | null {
  if (memoryAccessToken) return memoryAccessToken;
  try {
    memoryAccessToken = sessionStorage.getItem(ACCESS_TOKEN_KEY);
  } catch {
    memoryAccessToken = null;
  }
  return memoryAccessToken;
}

export function getRefreshToken(): string | null {
  if (memoryRefreshToken) return memoryRefreshToken;
  try {
    memoryRefreshToken = sessionStorage.getItem(REFRESH_TOKEN_KEY);
  } catch {
    memoryRefreshToken = null;
  }
  return memoryRefreshToken;
}

export function getStoredUserProfile(): UserProfileDto | null {
  try {
    const raw = sessionStorage.getItem(USER_PROFILE_KEY);
    if (!raw) return null;
    return JSON.parse(raw) as UserProfileDto;
  } catch {
    return null;
  }
}

export function setAuthSession(auth: AuthResponse): void {
  memoryAccessToken = auth.accessToken;
  memoryRefreshToken = auth.refreshToken;
  try {
    sessionStorage.setItem(ACCESS_TOKEN_KEY, auth.accessToken);
    sessionStorage.setItem(REFRESH_TOKEN_KEY, auth.refreshToken);
    sessionStorage.setItem(USER_PROFILE_KEY, JSON.stringify(auth.user));
  } catch {
    // Ignore storage quota errors
  }
}

export function setStoredUserProfile(user: UserProfileDto): void {
  try {
    sessionStorage.setItem(USER_PROFILE_KEY, JSON.stringify(user));
  } catch {
    // Ignore
  }
}

export function clearAuthSession(): void {
  memoryAccessToken = null;
  memoryRefreshToken = null;
  try {
    sessionStorage.removeItem(ACCESS_TOKEN_KEY);
    sessionStorage.removeItem(REFRESH_TOKEN_KEY);
    sessionStorage.removeItem(USER_PROFILE_KEY);
  } catch {
    // Ignore
  }
}

// Cleanup listeners notified on logout or forced session expiry (e.g., SignalR & MJPEG streams)
type CleanupListener = () => void;
const logoutCleanupListeners = new Set<CleanupListener>();

export function registerLogoutCleanup(listener: CleanupListener): () => void {
  logoutCleanupListeners.add(listener);
  return () => {
    logoutCleanupListeners.delete(listener);
  };
}

export function notifyLogoutCleanup(): void {
  for (const listener of Array.from(logoutCleanupListeners)) {
    try {
      listener();
    } catch {
      // Never let a single cleanup error block logout
    }
  }
}

type SessionExpiredListener = () => void;
const sessionExpiredListeners = new Set<SessionExpiredListener>();

export function registerSessionExpiredListener(listener: SessionExpiredListener): () => void {
  sessionExpiredListeners.add(listener);
  return () => {
    sessionExpiredListeners.delete(listener);
  };
}

function notifySessionExpired(): void {
  notifyLogoutCleanup();
  clearAuthSession();
  for (const listener of Array.from(sessionExpiredListeners)) {
    try {
      listener();
    } catch {
      // Ignore
    }
  }
}

export class ApiError extends Error {
  readonly status: number;
  readonly problem?: ProblemDetails;
  readonly fieldErrors: Record<string, string[]>;

  constructor(message: string, status: number, problem?: ProblemDetails) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
    this.fieldErrors = problem?.errors ?? {};
  }

  get allErrorMessages(): string[] {
    const messages: string[] = [];
    for (const [field, errs] of Object.entries(this.fieldErrors)) {
      for (const err of errs) {
        messages.push(field ? `${field}: ${err}` : err);
      }
    }
    if (messages.length === 0 && this.problem?.detail) {
      messages.push(this.problem.detail);
    }
    if (messages.length === 0 && this.message) {
      messages.push(this.message);
    }
    return messages;
  }
}

// Single-flight 401 refresh lock
let refreshInFlight: Promise<string | null> | null = null;

export async function refreshAccessTokenSingleFlight(): Promise<string | null> {
  if (refreshInFlight) {
    return refreshInFlight;
  }

  const refreshToken = getRefreshToken();
  if (!refreshToken) {
    notifySessionExpired();
    return null;
  }

  refreshInFlight = (async () => {
    try {
      const response = await fetch(buildApiUrl('/api/auth/refresh'), {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Accept: 'application/json',
        },
        body: JSON.stringify({ refreshToken }),
      });

      if (!response.ok) {
        notifySessionExpired();
        return null;
      }

      const data = (await response.json()) as AuthResponse;
      setAuthSession(data);
      return data.accessToken;
    } catch {
      notifySessionExpired();
      return null;
    } finally {
      refreshInFlight = null;
    }
  })();

  return refreshInFlight;
}

async function parseErrorResponse(response: Response): Promise<ApiError> {
  let problem: ProblemDetails | undefined;
  try {
    const contentType = response.headers.get('content-type') ?? '';
    if (contentType.includes('json')) {
      problem = (await response.json()) as ProblemDetails;
    } else {
      const text = await response.text();
      if (text) {
        problem = { detail: text, status: response.status };
      }
    }
  } catch {
    // Ignore parse error
  }

  const defaultMessage =
    response.status === 401
      ? 'Oturum süresi doldu veya kimlik doğrulama başarısız oldu.'
      : response.status === 403
        ? 'Bu işlem için yetkiniz bulunmuyor.'
        : response.status === 404
          ? 'İstenen kayıt bulunamadı.'
          : response.status === 409
            ? 'Kayıt çakışması oluştu.'
            : `Sunucu hatası (HTTP ${response.status}).`;

  const message = problem?.detail || problem?.title || defaultMessage;
  return new ApiError(message, response.status, problem);
}

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';
  body?: unknown;
  signal?: AbortSignal;
  skipAuth?: boolean;
  headers?: Record<string, string>;
}

export interface ResponseWithMeta<T> {
  data: T;
  aiSync: AiSyncMeta;
  headers: Headers;
}

function parseAiSyncMeta(headers: Headers): AiSyncMeta {
  const rawStatus = headers.get('X-Ai-Sync-Status')?.toLowerCase() ?? null;
  let status: AiSyncStatus = null;
  if (rawStatus === 'synced' || rawStatus === 'not_running' || rawStatus === 'failed') {
    status = rawStatus;
  }
  const message = headers.get('X-Ai-Sync-Message');
  return { status, message };
}

export async function fetchAuthorized(
  path: string,
  options: RequestOptions = {},
  isRetry = false
): Promise<Response> {
  const url = buildApiUrl(path);
  const headers = new Headers(options.headers);

  const isFormData = typeof FormData !== 'undefined' && options.body instanceof FormData;
  if (options.body !== undefined && !isFormData && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }

  if (!options.skipAuth) {
    const token = getAccessToken();
    if (token) {
      headers.set('Authorization', `Bearer ${token}`);
    }
  }

  const response = await fetch(url, {
    method: options.method ?? 'GET',
    headers,
    body:
      options.body !== undefined
        ? isFormData
          ? (options.body as FormData)
          : JSON.stringify(options.body)
        : undefined,
    signal: options.signal,
  });

  const isAuthEndpoint =
    path.startsWith('/api/auth/login') || path.startsWith('/api/auth/refresh');

  if (response.status === 401 && !options.skipAuth && !isAuthEndpoint && !isRetry) {
    const newToken = await refreshAccessTokenSingleFlight();
    if (newToken) {
      return fetchAuthorized(path, options, true);
    }
  }

  return response;
}

export async function apiRequestWithMeta<T>(
  path: string,
  options: RequestOptions = {}
): Promise<ResponseWithMeta<T>> {
  const response = await fetchAuthorized(path, {
    ...options,
    headers: {
      Accept: 'application/json',
      ...options.headers,
    },
  });

  if (!response.ok) {
    throw await parseErrorResponse(response);
  }

  const aiSync = parseAiSyncMeta(response.headers);

  if (response.status === 204) {
    return { data: undefined as T, aiSync, headers: response.headers };
  }

  const contentType = response.headers.get('content-type') ?? '';
  if (!contentType.includes('json')) {
    return { data: undefined as T, aiSync, headers: response.headers };
  }

  const data = (await response.json()) as T;
  return { data, aiSync, headers: response.headers };
}

export async function apiRequest<T>(path: string, options: RequestOptions = {}): Promise<T> {
  const { data } = await apiRequestWithMeta<T>(path, options);
  return data;
}

export async function apiFetchBlob(path: string, signal?: AbortSignal): Promise<Blob> {
  const response = await fetchAuthorized(path, {
    method: 'GET',
    signal,
  });

  if (!response.ok) {
    throw await parseErrorResponse(response);
  }

  return response.blob();
}
