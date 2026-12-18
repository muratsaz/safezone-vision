export type RoleName = 'Admin' | 'SafetyOfficer' | 'Viewer';

export type ViolationType = 'NoHelmet' | 'NoVest' | 'DangerZoneEntry';

export type ViolationStatus = 'New' | 'Reviewed' | 'Resolved' | 'FalsePositive';

export type CameraSourceType = 'Rtsp' | 'VideoFile' | 'Webcam';

export type StreamConnectionState =
  | 'connected'
  | 'reconnecting'
  | 'disconnected'
  | 'stopped'
  | 'idle';

export interface UserProfileDto {
  id: string;
  email: string;
  fullName: string;
  roles: string[];
}

export interface AuthResponse {
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
  user: UserProfileDto;
}

export interface SiteDto {
  id: string;
  name: string;
  isActive: boolean;
  activeCameraCount: number;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface CreateSiteRequest {
  name: string;
  isActive: boolean;
}

export interface UpdateSiteRequest {
  name: string;
  isActive: boolean;
}

export interface CameraDto {
  id: string;
  siteId: string;
  siteName: string;
  name: string;
  sourceType: CameraSourceType;
  maskedSourceUri: string;
  isActive: boolean;
  activeDangerZoneCount: number;
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface CreateCameraRequest {
  siteId: string;
  name: string;
  sourceType: CameraSourceType;
  sourceUri: string;
  isActive: boolean;
}

export interface UpdateCameraRequest {
  siteId: string;
  name: string;
  sourceType: CameraSourceType;
  sourceUri?: string | null;
  isActive: boolean;
}

export interface CameraStreamStatusDto {
  cameraId: string;
  connectionState: StreamConnectionState | string;
  reconnectAttempts?: number;
  framesProcessed?: number;
  lastError?: string | null;
  lastFrameAtUtc?: string | null;
  fps?: number | null;
}

export interface PolygonPointDto {
  x: number;
  y: number;
}

export interface DangerZoneDto {
  id: string;
  cameraId: string;
  cameraName: string;
  name: string;
  isActive: boolean;
  polygon: PolygonPointDto[];
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface CreateDangerZoneRequest {
  cameraId: string;
  name: string;
  polygon: PolygonPointDto[];
  isActive: boolean;
}

export interface UpdateDangerZoneRequest {
  name: string;
  polygon: PolygonPointDto[];
  isActive: boolean;
}

export type AiSyncStatus = 'synced' | 'not_running' | 'failed' | null;

export interface AiSyncMeta {
  status: AiSyncStatus;
  message: string | null;
}

export interface ViolationEventDto {
  id: string;
  eventId: string;
  cameraId: string;
  cameraName: string;
  cameraIsDeleted: boolean;
  dangerZoneId: string | null;
  dangerZoneName: string | null;
  dangerZoneIsDeleted: boolean;
  trackId: string | null;
  violationType: ViolationType;
  occurredAtUtc: string;
  receivedAtUtc: string;
  modelScore: number | null;
  modelScoreSubject: string | null;
  hasEvidence: boolean;
  evidenceContentType: string | null;
  evidenceSizeBytes: number | null;
  status: ViolationStatus;
  reviewedByUserId: string | null;
  reviewedByUserName: string | null;
  reviewedAtUtc: string | null;
  reviewNotes: string | null;
  createdAtUtc: string;
}

export interface ReviewViolationRequest {
  status: ViolationStatus;
  reviewNotes: string | null;
}

export interface ViolationFilterParams {
  siteId?: string;
  cameraId?: string;
  dangerZoneId?: string;
  violationType?: ViolationType | '';
  status?: ViolationStatus | '';
  fromUtc?: string;
  toUtc?: string;
  page?: number;
  pageSize?: number;
}

export interface PagedResult<T> {
  items: T[];
  totalCount: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

export interface CameraViolationSummaryDto {
  cameraId: string;
  cameraName: string;
  cameraIsDeleted: boolean;
  totalCount: number;
  newCount: number;
  reviewedCount: number;
  resolvedCount: number;
  falsePositiveCount: number;
}

export interface ViolationTrendBucketDto {
  bucketStartUtc: string;
  totalCount: number;
  noHelmetCount: number;
  noVestCount: number;
  dangerZoneEntryCount: number;
}

export interface RoleDto {
  id: string;
  name: string;
  description: string | null;
}

export interface UserDto {
  id: string;
  email: string;
  fullName: string;
  isActive: boolean;
  roles: string[];
  createdAtUtc: string;
  updatedAtUtc: string | null;
}

export interface CreateUserRequest {
  email: string;
  fullName: string;
  password: string;
  roles: string[];
  isActive: boolean;
}

export interface UpdateUserRequest {
  fullName: string;
  isActive: boolean;
  roles: string[];
  newPassword?: string | null;
}

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  errors?: Record<string, string[]>;
  traceId?: string;
}

export interface ImageAnalysisPpeDecision {
  status: 'COMPLIANT' | 'VIOLATION' | 'UNCERTAIN';
  reason: string;
  modelScore: number | null;
  modelScoreSubject: string | null;
}

export interface ImageAnalysisPersonAssessment {
  trackId: string;
  helmet: ImageAnalysisPpeDecision;
  vest: ImageAnalysisPpeDecision;
  violatedZoneIds: string[];
  violatedZoneNames: string[];
}

export interface ImageAnalysisResultDto {
  annotatedImageBase64: string;
  imageWidth: number;
  imageHeight: number;
  personCount: number;
  confidenceThreshold: number;
  assessments: ImageAnalysisPersonAssessment[];
  violations: {
    trackId: string;
    violationType: ViolationType;
    dangerZoneName: string | null;
    modelScore: number | null;
    modelScoreSubject: string | null;
  }[];
}
