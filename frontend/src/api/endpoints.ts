import type {
  AuthResponse,
  CameraDto,
  CameraStreamStatusDto,
  CameraViolationSummaryDto,
  CreateCameraRequest,
  CreateDangerZoneRequest,
  CreateSiteRequest,
  CreateUserRequest,
  DangerZoneDto,
  ImageAnalysisResultDto,
  PagedResult,
  ReviewViolationRequest,
  RoleDto,
  SiteDto,
  UpdateCameraRequest,
  UpdateDangerZoneRequest,
  UpdateSiteRequest,
  UpdateUserRequest,
  UserDto,
  UserProfileDto,
  ViolationEventDto,
  ViolationFilterParams,
  ViolationStatus,
  ViolationTrendBucketDto,
  ViolationType,
} from '../types/api';
import { apiFetchBlob, apiRequest, apiRequestWithMeta, type ResponseWithMeta } from './httpClient';

function toQueryString(params: Record<string, string | number | boolean | undefined | null>): string {
  const sp = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== null && value !== '') {
      sp.set(key, String(value));
    }
  }
  const qs = sp.toString();
  return qs ? `?${qs}` : '';
}

// --- Auth ---
export const authApi = {
  login: (email: string, password: string) =>
    apiRequest<AuthResponse>('/api/auth/login', {
      method: 'POST',
      body: { email, password },
      skipAuth: true,
    }),

  me: () => apiRequest<UserProfileDto>('/api/auth/me'),

  logout: (refreshToken: string | null) =>
    apiRequest<void>('/api/auth/logout', {
      method: 'POST',
      body: refreshToken ? { refreshToken } : undefined,
    }),
};

// --- Sites ---
export const sitesApi = {
  getAll: (includeInactive = false) =>
    apiRequest<SiteDto[]>(`/api/sites${toQueryString({ includeInactive })}`),

  create: (request: CreateSiteRequest) =>
    apiRequest<SiteDto>('/api/sites', { method: 'POST', body: request }),

  update: (id: string, request: UpdateSiteRequest) =>
    apiRequest<SiteDto>(`/api/sites/${id}`, { method: 'PUT', body: request }),

  delete: (id: string) =>
    apiRequest<void>(`/api/sites/${id}`, { method: 'DELETE' }),
};

// --- Cameras & Live Stream ---
export const camerasApi = {
  getAll: (params?: { siteId?: string; includeInactive?: boolean }) =>
    apiRequest<CameraDto[]>(
      `/api/cameras${toQueryString({
        siteId: params?.siteId,
        includeInactive: params?.includeInactive,
      })}`
    ),

  create: (request: CreateCameraRequest) =>
    apiRequest<CameraDto>('/api/cameras', { method: 'POST', body: request }),

  update: (id: string, request: UpdateCameraRequest) =>
    apiRequest<CameraDto>(`/api/cameras/${id}`, { method: 'PUT', body: request }),

  delete: (id: string) =>
    apiRequest<void>(`/api/cameras/${id}`, { method: 'DELETE' }),

  getStreamStatus: (cameraId: string, signal?: AbortSignal) =>
    apiRequest<CameraStreamStatusDto>(`/api/cameras/${cameraId}/stream/status`, { signal }),

  analyzeImage: (cameraId: string, file: File) => {
    const form = new FormData();
    form.append('image', file);
    return apiRequest<ImageAnalysisResultDto>(`/api/cameras/${cameraId}/analyze-image`, {
      method: 'POST',
      body: form,
    });
  },
};

// --- Danger Zones ---
export const dangerZonesApi = {
  getByCamera: (cameraId: string, includeInactive = true, signal?: AbortSignal) =>
    apiRequest<DangerZoneDto[]>(
      `/api/cameras/${cameraId}/danger-zones${toQueryString({ includeInactive })}`,
      { signal }
    ),

  create: (cameraId: string, request: CreateDangerZoneRequest): Promise<ResponseWithMeta<DangerZoneDto>> =>
    apiRequestWithMeta<DangerZoneDto>(`/api/cameras/${cameraId}/danger-zones`, {
      method: 'POST',
      body: request,
    }),

  update: (id: string, request: UpdateDangerZoneRequest): Promise<ResponseWithMeta<DangerZoneDto>> =>
    apiRequestWithMeta<DangerZoneDto>(`/api/danger-zones/${id}`, {
      method: 'PUT',
      body: request,
    }),

  delete: (id: string): Promise<ResponseWithMeta<void>> =>
    apiRequestWithMeta<void>(`/api/danger-zones/${id}`, {
      method: 'DELETE',
    }),

  syncAi: (cameraId: string): Promise<ResponseWithMeta<unknown>> =>
    apiRequestWithMeta<unknown>(`/api/cameras/${cameraId}/danger-zones/sync-ai`, {
      method: 'POST',
    }),
};

// --- Violations & Analytics ---
export const violationsApi = {
  getPaged: (filters: ViolationFilterParams = {}, signal?: AbortSignal) =>
    apiRequest<PagedResult<ViolationEventDto>>(
      `/api/violations${toQueryString({
        siteId: filters.siteId,
        cameraId: filters.cameraId,
        dangerZoneId: filters.dangerZoneId,
        violationType: filters.violationType,
        status: filters.status,
        fromUtc: filters.fromUtc,
        toUtc: filters.toUtc,
        page: filters.page ?? 1,
        pageSize: filters.pageSize ?? 15,
      })}`,
      { signal }
    ),

  getById: (id: string) => apiRequest<ViolationEventDto>(`/api/violations/${id}`),

  getEvidenceBlob: (id: string, signal?: AbortSignal) =>
    apiFetchBlob(`/api/violations/${id}/evidence`, signal),

  review: (id: string, request: ReviewViolationRequest) =>
    apiRequest<ViolationEventDto>(`/api/violations/${id}/review`, {
      method: 'PATCH',
      body: request,
    }),

  getSummaryByCamera: (
    params?: {
      fromUtc?: string;
      toUtc?: string;
      siteId?: string;
      cameraId?: string;
      violationType?: ViolationType;
      status?: ViolationStatus;
    },
    signal?: AbortSignal
  ) =>
    apiRequest<CameraViolationSummaryDto[]>(
      `/api/violations/summary/by-camera${toQueryString({
        fromUtc: params?.fromUtc,
        toUtc: params?.toUtc,
        siteId: params?.siteId,
        cameraId: params?.cameraId,
        violationType: params?.violationType,
        status: params?.status,
      })}`,
      { signal }
    ),

  getTrends: (
    params?: {
      fromUtc?: string;
      toUtc?: string;
      siteId?: string;
      cameraId?: string;
      violationType?: ViolationType;
      status?: ViolationStatus;
      granularity?: 'daily' | 'weekly';
    },
    signal?: AbortSignal
  ) =>
    apiRequest<ViolationTrendBucketDto[]>(
      `/api/violations/summary/trends${toQueryString({
        fromUtc: params?.fromUtc,
        toUtc: params?.toUtc,
        siteId: params?.siteId,
        cameraId: params?.cameraId,
        violationType: params?.violationType,
        status: params?.status,
        granularity: params?.granularity ?? 'daily',
      })}`,
      { signal }
    ),
};

// --- Users & Roles (Admin) ---
export const usersApi = {
  getRoles: () => apiRequest<RoleDto[]>('/api/roles'),

  getAll: () => apiRequest<UserDto[]>('/api/users'),

  create: (request: CreateUserRequest) =>
    apiRequest<UserDto>('/api/users', { method: 'POST', body: request }),

  update: (id: string, request: UpdateUserRequest) =>
    apiRequest<UserDto>(`/api/users/${id}`, { method: 'PUT', body: request }),

  delete: (id: string) =>
    apiRequest<void>(`/api/users/${id}`, { method: 'DELETE' }),
};
