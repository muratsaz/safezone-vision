import React, { useEffect, useState } from 'react';
import { Activity, AlertTriangle, Bell, Camera, RefreshCw, Wifi, WifiOff } from 'lucide-react';
import { camerasApi, sitesApi } from '../api/endpoints';
import { MjpegViewer } from '../components/MjpegViewer';
import { PhotoAnalyzeCard } from '../components/PhotoAnalyzeCard';
import { ViolationDetailModal } from '../components/ViolationDetailModal';
import { useAuth } from '../auth/AuthContext';
import { useViolationHub } from '../realtime/useViolationHub';
import type {
  CameraDto,
  CameraStreamStatusDto,
  SiteDto,
  ViolationEventDto,
} from '../types/api';
import {
  formatDateTimeTr,
  formatModelScore,
  getStreamStatusDisplay,
  getViolationStatusBadgeClass,
  getViolationStatusLabel,
  getViolationTypeBadgeClass,
  getViolationTypeLabel,
} from '../utils/labels';

export const LiveMonitoringPage: React.FC = () => {
  const { canReviewViolations } = useAuth();
  const [sites, setSites] = useState<SiteDto[]>([]);
  const [selectedSiteId, setSelectedSiteId] = useState<string>('');
  const [cameras, setCameras] = useState<CameraDto[]>([]);
  const [selectedCameraId, setSelectedCameraId] = useState<string>('');
  const [streamStatus, setStreamStatus] = useState<CameraStreamStatusDto | null>(null);
  const [selectedViolation, setSelectedViolation] = useState<ViolationEventDto | null>(null);
  const [filterFeedByCamera, setFilterFeedByCamera] = useState(false);

  const { violations, hubStatus, isLoadingInitial, refreshFeed, updateViolationInFeed } =
    useViolationHub(true);

  // Load sites
  useEffect(() => {
    let active = true;
    sitesApi
      .getAll(false)
      .then((list) => {
        if (!active) return;
        setSites(list);
        if (list.length > 0) {
          setSelectedSiteId((prev) => prev || list[0].id);
        }
      })
      .catch(() => {
        if (active) setSites([]);
      });
    return () => {
      active = false;
    };
  }, []);

  // Load cameras for selected site
  useEffect(() => {
    if (!selectedSiteId) {
      setCameras([]);
      setSelectedCameraId('');
      return;
    }

    let active = true;
    camerasApi
      .getAll({ siteId: selectedSiteId, includeInactive: false })
      .then((list) => {
        if (!active) return;
        setCameras(list);
        setSelectedCameraId((prev) =>
          list.some((c) => c.id === prev) ? prev : list[0]?.id ?? ''
        );
      })
      .catch(() => {
        if (active) {
          setCameras([]);
          setSelectedCameraId('');
        }
      });

    return () => {
      active = false;
    };
  }, [selectedSiteId]);

  // Poll camera stream status every 2.5s
  useEffect(() => {
    if (!selectedCameraId) {
      setStreamStatus(null);
      return;
    }

    let active = true;
    let controller = new AbortController();

    const pollStatus = async () => {
      controller.abort();
      controller = new AbortController();
      try {
        const status = await camerasApi.getStreamStatus(selectedCameraId, controller.signal);
        if (active) {
          setStreamStatus(status);
        }
      } catch (err) {
        if (err instanceof DOMException && err.name === 'AbortError') return;
        if (active) {
          setStreamStatus({
            cameraId: selectedCameraId,
            connectionState: 'disconnected',
            lastError: 'Akış durumu alınamadı.',
          });
        }
      }
    };

    void pollStatus();
    const timer = window.setInterval(() => {
      void pollStatus();
    }, 2500);

    return () => {
      active = false;
      window.clearInterval(timer);
      controller.abort();
    };
  }, [selectedCameraId]);

  const statusDisplay = getStreamStatusDisplay(streamStatus?.connectionState);
  const selectedCamera = cameras.find((c) => c.id === selectedCameraId) ?? null;

  const displayedViolations = filterFeedByCamera && selectedCameraId
    ? violations.filter((v) => v.cameraId === selectedCameraId)
    : violations;

  return (
    <div className="space-y-6">
      {/* Page Header */}
      <div className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-slate-900 sm:text-2xl">Canlı İzleme</h1>
          <p className="mt-1 text-sm text-slate-500">
            Gerçek zamanlı kamera akışlarını ve anlık İSG ihlal bildirimlerini takip edin.
          </p>
        </div>

        {/* SignalR Hub Indicator */}
        <div className="inline-flex items-center gap-2 self-start rounded-full border border-slate-200 bg-white px-3.5 py-1.5 text-xs font-medium text-slate-700 shadow-2xs sm:self-auto">
          {hubStatus === 'connected' ? (
            <>
              <Wifi className="h-3.5 w-3.5 text-emerald-500" />
              <span>Anlık Bildirim: Bağlı</span>
            </>
          ) : hubStatus === 'reconnecting' || hubStatus === 'connecting' ? (
            <>
              <RefreshCw className="h-3.5 w-3.5 animate-spin text-amber-500" />
              <span>Anlık Bildirim: Yeniden Bağlanıyor</span>
            </>
          ) : (
            <>
              <WifiOff className="h-3.5 w-3.5 text-red-500" />
              <span>Anlık Bildirim: Bağlantı Yok</span>
            </>
          )}
        </div>
      </div>

      {/* Site & Camera Selectors */}
      <div className="grid grid-cols-1 gap-4 rounded-xl border border-slate-200 bg-white p-4 shadow-2xs sm:grid-cols-2 lg:grid-cols-3">
        <div>
          <label htmlFor="live-site" className="mb-1 block text-xs font-semibold text-slate-600">
            Tesis Seçimi
          </label>
          <select
            id="live-site"
            value={selectedSiteId}
            onChange={(e) => setSelectedSiteId(e.target.value)}
            className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:ring-2 focus:ring-amber-500/20 focus:outline-none"
          >
            {sites.length === 0 ? (
              <option value="">Aktif tesis bulunamadı</option>
            ) : (
              sites.map((site) => (
                <option key={site.id} value={site.id}>
                  {site.name} ({site.activeCameraCount} kamera)
                </option>
              ))
            )}
          </select>
        </div>

        <div>
          <label htmlFor="live-camera" className="mb-1 block text-xs font-semibold text-slate-600">
            Kamera Seçimi
          </label>
          <select
            id="live-camera"
            value={selectedCameraId}
            onChange={(e) => setSelectedCameraId(e.target.value)}
            disabled={cameras.length === 0}
            className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:ring-2 focus:ring-amber-500/20 focus:outline-none disabled:bg-slate-100"
          >
            {cameras.length === 0 ? (
              <option value="">Kamera bulunamadı</option>
            ) : (
              cameras.map((cam) => (
                <option key={cam.id} value={cam.id}>
                  {cam.name}
                </option>
              ))
            )}
          </select>
        </div>

        <div className="flex flex-col justify-end">
          <div className="flex items-center justify-between rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
            <span className="text-xs font-medium text-slate-600">Akış Durumu</span>
            <span
              className={`inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs font-semibold ${statusDisplay.badgeClass}`}
            >
              <span className={`h-2 w-2 rounded-full ${statusDisplay.dotClass}`} />
              {statusDisplay.label}
            </span>
          </div>
        </div>
      </div>

      {/* Main Grid: Video + Live Feed */}
      <div className="grid grid-cols-1 gap-6 xl:grid-cols-3">
        {/* Camera Stream Column */}
        <div className="space-y-4 xl:col-span-2">
          <div className="overflow-hidden rounded-xl border border-slate-200 bg-white p-4 shadow-2xs">
            <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2">
                <Camera className="h-4.5 w-4.5 text-slate-600" />
                <h2 className="text-sm font-bold text-slate-900">
                  {selectedCamera ? selectedCamera.name : 'Kamera Seçilmedi'}
                </h2>
              </div>
              {selectedCamera && (
                <span className="text-xs text-slate-500">
                  Aktif Tehlikeli Bölge: <strong>{selectedCamera.activeDangerZoneCount}</strong>
                </span>
              )}
            </div>

            <MjpegViewer
              cameraId={selectedCameraId || null}
              connectionState={statusDisplay.normalized}
            />

            {/* Stream Telemetry Bar */}
            <div className="mt-4 grid grid-cols-2 gap-3 sm:grid-cols-3">
              <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
                <div className="text-[11px] font-medium text-slate-500">İşlenen Kare</div>
                <div className="mt-0.5 flex items-center gap-1.5 text-sm font-bold text-slate-900">
                  <Activity className="h-3.5 w-3.5 text-amber-500" />
                  {streamStatus?.framesProcessed ?? 0}
                </div>
              </div>
              <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
                <div className="text-[11px] font-medium text-slate-500">Yeniden Bağlanma</div>
                <div className="mt-0.5 text-sm font-bold text-slate-900">
                  {streamStatus?.reconnectAttempts ?? 0}
                </div>
              </div>
              <div className="col-span-2 rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 sm:col-span-1">
                <div className="text-[11px] font-medium text-slate-500">Son Hata</div>
                <div className="mt-0.5 truncate text-xs font-medium text-slate-700" title={streamStatus?.lastError ?? ''}>
                  {streamStatus?.lastError || 'Yok'}
                </div>
              </div>
            </div>
          </div>

          {canReviewViolations && (
            <PhotoAnalyzeCard
              cameraId={selectedCameraId || null}
              cameraName={selectedCamera?.name}
            />
          )}
        </div>

        {/* Live Violations Feed Column */}
        <div className="flex flex-col rounded-xl border border-slate-200 bg-white shadow-2xs xl:max-h-[680px]">
          <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3.5">
            <div className="flex items-center gap-2">
              <Bell className="h-4 w-4 text-amber-500" />
              <h2 className="text-sm font-bold text-slate-900">Canlı İhlal Akışı</h2>
              <span className="rounded-full bg-slate-100 px-2 py-0.5 text-xs font-semibold text-slate-700">
                {displayedViolations.length}
              </span>
            </div>
            <button
              type="button"
              onClick={() => void refreshFeed()}
              title="Akışı yenile"
              className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-800"
            >
              <RefreshCw className="h-3.5 w-3.5" />
            </button>
          </div>

          <div className="border-b border-slate-100 bg-slate-50/70 px-4 py-2">
            <label className="inline-flex cursor-pointer items-center gap-2 text-xs text-slate-600">
              <input
                type="checkbox"
                checked={filterFeedByCamera}
                onChange={(e) => setFilterFeedByCamera(e.target.checked)}
                className="h-3.5 w-3.5 rounded border-slate-300 text-amber-500 focus:ring-amber-500"
              />
              <span>Yalnızca seçili kamerayı göster</span>
            </label>
          </div>

          <div className="flex-1 divide-y divide-slate-100 overflow-y-auto">
            {isLoadingInitial ? (
              <div className="p-6 text-center text-xs text-slate-500">
                Son ihlaller yükleniyor...
              </div>
            ) : displayedViolations.length === 0 ? (
              <div className="flex flex-col items-center justify-center gap-2 p-8 text-center text-slate-400">
                <AlertTriangle className="h-7 w-7 text-slate-300" />
                <p className="text-xs font-medium text-slate-500">
                  Henüz canlı ihlal kaydı bulunmuyor.
                </p>
              </div>
            ) : (
              displayedViolations.map((item) => (
                <button
                  key={item.eventId}
                  type="button"
                  onClick={() => setSelectedViolation(item)}
                  className="w-full px-4 py-3 text-left transition-colors hover:bg-slate-50"
                >
                  <div className="flex items-start justify-between gap-2">
                    <span
                      className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[11px] font-semibold ${getViolationTypeBadgeClass(item.violationType)}`}
                    >
                      {getViolationTypeLabel(item.violationType)}
                    </span>
                    <span
                      className={`inline-flex items-center rounded-full border px-2 py-0.5 text-[10px] font-semibold ${getViolationStatusBadgeClass(item.status)}`}
                    >
                      {getViolationStatusLabel(item.status)}
                    </span>
                  </div>
                  <div className="mt-1.5 text-xs font-semibold text-slate-800">
                    {item.cameraName}
                    {item.cameraIsDeleted && (
                      <span className="ml-1 text-[10px] font-normal text-slate-500">(Silinmiş)</span>
                    )}
                  </div>
                  <div className="mt-1 flex items-center justify-between text-[11px] text-slate-500">
                    <span>{formatDateTimeTr(item.occurredAtUtc)}</span>
                    <span>
                      {item.dangerZoneName
                        ? item.dangerZoneName
                        : `Skor: ${formatModelScore(item.violationType, item.modelScore)}`}
                    </span>
                  </div>
                </button>
              ))
            )}
          </div>
        </div>
      </div>

      {/* Violation Detail Modal */}
      <ViolationDetailModal
        violation={selectedViolation}
        onClose={() => setSelectedViolation(null)}
        onUpdated={(updated) => {
          setSelectedViolation(updated);
          updateViolationInFeed(updated);
        }}
      />
    </div>
  );
};
