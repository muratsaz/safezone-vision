import type {
  CameraSourceType,
  StreamConnectionState,
  ViolationStatus,
  ViolationType,
} from '../types/api';

export const VIOLATION_TYPE_LABELS: Record<ViolationType, string> = {
  NoHelmet: 'Baret Eksik',
  NoVest: 'Yelek Eksik',
  DangerZoneEntry: 'Tehlikeli Bölge Girişi',
};

export const VIOLATION_STATUS_LABELS: Record<ViolationStatus, string> = {
  New: 'Yeni',
  Reviewed: 'İncelendi',
  Resolved: 'Çözüldü',
  FalsePositive: 'Yanlış Alarm',
};

export const CAMERA_SOURCE_TYPE_LABELS: Record<CameraSourceType, string> = {
  Rtsp: 'RTSP Akışı',
  VideoFile: 'Video Dosyası',
  Webcam: 'Web Kamerası',
};

export const ROLE_LABELS: Record<string, string> = {
  Admin: 'Yönetici',
  SafetyOfficer: 'İSG Uzmanı',
  Viewer: 'İzleyici',
};

export function getViolationTypeLabel(type: ViolationType | string): string {
  return VIOLATION_TYPE_LABELS[type as ViolationType] ?? type;
}

export function getViolationStatusLabel(status: ViolationStatus | string): string {
  return VIOLATION_STATUS_LABELS[status as ViolationStatus] ?? status;
}

export function getCameraSourceTypeLabel(sourceType: CameraSourceType | string): string {
  return CAMERA_SOURCE_TYPE_LABELS[sourceType as CameraSourceType] ?? sourceType;
}

export function getRoleLabel(role: string): string {
  return ROLE_LABELS[role] ?? role;
}

export function getViolationTypeBadgeClass(type: ViolationType | string): string {
  switch (type) {
    case 'NoHelmet':
      return 'bg-amber-100 text-amber-800 border-amber-200';
    case 'NoVest':
      return 'bg-orange-100 text-orange-800 border-orange-200';
    case 'DangerZoneEntry':
      return 'bg-rose-100 text-rose-800 border-rose-200';
    default:
      return 'bg-slate-100 text-slate-700 border-slate-200';
  }
}

export function getViolationStatusBadgeClass(status: ViolationStatus | string): string {
  switch (status) {
    case 'New':
      return 'bg-red-100 text-red-800 border-red-200';
    case 'Reviewed':
      return 'bg-sky-100 text-sky-800 border-sky-200';
    case 'Resolved':
      return 'bg-emerald-100 text-emerald-800 border-emerald-200';
    case 'FalsePositive':
      return 'bg-slate-200 text-slate-700 border-slate-300';
    default:
      return 'bg-slate-100 text-slate-700 border-slate-200';
  }
}

export interface StreamStatusDisplay {
  label: string;
  badgeClass: string;
  dotClass: string;
  normalized: StreamConnectionState;
}

export function getStreamStatusDisplay(rawState: string | undefined | null): StreamStatusDisplay {
  const state = (rawState ?? 'stopped').toLowerCase();
  switch (state) {
    case 'connected':
      return {
        label: 'Canlı',
        badgeClass: 'bg-emerald-100 text-emerald-800 border-emerald-300',
        dotClass: 'bg-emerald-500 animate-pulse',
        normalized: 'connected',
      };
    case 'reconnecting':
      return {
        label: 'Yeniden Bağlanıyor',
        badgeClass: 'bg-amber-100 text-amber-800 border-amber-300',
        dotClass: 'bg-amber-500 animate-pulse',
        normalized: 'reconnecting',
      };
    case 'disconnected':
      return {
        label: 'Bağlantı Kesildi',
        badgeClass: 'bg-red-100 text-red-800 border-red-300',
        dotClass: 'bg-red-500',
        normalized: 'disconnected',
      };
    case 'idle':
      return {
        label: 'Durduruldu',
        badgeClass: 'bg-slate-200 text-slate-700 border-slate-300',
        dotClass: 'bg-slate-400',
        normalized: 'idle',
      };
    case 'stopped':
    default:
      return {
        label: 'Durduruldu',
        badgeClass: 'bg-slate-200 text-slate-700 border-slate-300',
        dotClass: 'bg-slate-400',
        normalized: 'stopped',
      };
  }
}

export function formatDateTimeTr(isoString: string | null | undefined): string {
  if (!isoString) return '—';
  const d = new Date(isoString);
  if (Number.isNaN(d.getTime())) return '—';
  return new Intl.DateTimeFormat('tr-TR', {
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  }).format(d);
}

export function formatShortDateTr(isoString: string | null | undefined): string {
  if (!isoString) return '—';
  const d = new Date(isoString);
  if (Number.isNaN(d.getTime())) return '—';
  return new Intl.DateTimeFormat('tr-TR', {
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
  }).format(d);
}

export function formatModelScore(
  violationType: ViolationType | string,
  modelScore: number | null | undefined
): string {
  if (violationType === 'DangerZoneEntry' || modelScore === null || modelScore === undefined) {
    return '—';
  }
  return `%${(modelScore * 100).toFixed(1)}`;
}
