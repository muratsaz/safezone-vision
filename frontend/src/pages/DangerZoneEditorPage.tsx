import React, { useCallback, useEffect, useRef, useState } from 'react';
import {
  AlertTriangle,
  Camera,
  CheckCircle2,
  Edit3,
  Info,
  Plus,
  Power,
  RefreshCw,
  Trash2,
} from 'lucide-react';
import { camerasApi, dangerZonesApi, sitesApi } from '../api/endpoints';
import { ApiError, fetchAuthorized, registerLogoutCleanup } from '../api/httpClient';
import { PolygonCanvas } from '../components/PolygonCanvas';
import type {
  AiSyncMeta,
  CameraDto,
  DangerZoneDto,
  PolygonPointDto,
  SiteDto,
} from '../types/api';

function findJpegMarkers(buffer: Uint8Array, b1: number, b2: number, start = 0): number {
  for (let i = start; i < buffer.length - 1; i++) {
    if (buffer[i] === b1 && buffer[i + 1] === b2) return i;
  }
  return -1;
}

export const DangerZoneEditorPage: React.FC = () => {
  const [sites, setSites] = useState<SiteDto[]>([]);
  const [selectedSiteId, setSelectedSiteId] = useState('');
  const [cameras, setCameras] = useState<CameraDto[]>([]);
  const [selectedCameraId, setSelectedCameraId] = useState('');
  const [zones, setZones] = useState<DangerZoneDto[]>([]);
  const [loadingZones, setLoadingZones] = useState(false);

  // Reference camera frame URL & race-condition guards
  const [frameUrl, setFrameUrl] = useState<string | null>(null);
  const [capturingFrame, setCapturingFrame] = useState(false);
  const frameUrlRef = useRef<string | null>(null);
  const activeCameraIdRef = useRef<string>('');
  const zoneAbortRef = useRef<AbortController | null>(null);
  const frameAbortRef = useRef<AbortController | null>(null);
  const zoneReqSeqRef = useRef<number>(0);
  const frameReqSeqRef = useRef<number>(0);

  // Editor form state
  const [editingZoneId, setEditingZoneId] = useState<string | null>(null);
  const [zoneName, setZoneName] = useState('');
  const [zoneIsActive, setZoneIsActive] = useState(true);
  const [points, setPoints] = useState<PolygonPointDto[]>([]);
  const [isClosed, setIsClosed] = useState(false);
  const [isSaving, setIsSaving] = useState(false);

  // Feedback & AI Sync banners
  const [validationErrors, setValidationErrors] = useState<string[]>([]);
  const [aiSyncBanner, setAiSyncBanner] = useState<AiSyncMeta | null>(null);
  const [retryingSync, setRetryingSync] = useState(false);

  // Load sites
  useEffect(() => {
    sitesApi
      .getAll(true)
      .then((list) => {
        setSites(list);
        if (list.length > 0) setSelectedSiteId((prev) => prev || list[0].id);
      })
      .catch(() => setSites([]));
  }, []);

  // Load cameras for selected site
  useEffect(() => {
    if (!selectedSiteId) {
      setCameras([]);
      setSelectedCameraId('');
      return;
    }

    let cancelled = false;
    camerasApi
      .getAll({ siteId: selectedSiteId, includeInactive: true })
      .then((list) => {
        if (cancelled) return;
        setCameras(list);
        setSelectedCameraId((prev) =>
          list.some((c) => c.id === prev) ? prev : list[0]?.id ?? ''
        );
      })
      .catch(() => {
        if (cancelled) return;
        setCameras([]);
        setSelectedCameraId('');
      });

    return () => {
      cancelled = true;
    };
  }, [selectedSiteId]);

  // Load zones for selected camera with abort + sequence guard
  const loadZones = useCallback(async (cameraId: string) => {
    zoneAbortRef.current?.abort();
    zoneAbortRef.current = null;

    if (!cameraId) {
      setZones([]);
      setLoadingZones(false);
      return;
    }

    const controller = new AbortController();
    zoneAbortRef.current = controller;
    const seq = ++zoneReqSeqRef.current;
    setLoadingZones(true);

    try {
      const list = await dangerZonesApi.getByCamera(cameraId, true, controller.signal);
      if (
        controller.signal.aborted ||
        activeCameraIdRef.current !== cameraId ||
        zoneReqSeqRef.current !== seq
      ) {
        return;
      }
      setZones(list);
    } catch {
      if (
        controller.signal.aborted ||
        activeCameraIdRef.current !== cameraId ||
        zoneReqSeqRef.current !== seq
      ) {
        return;
      }
      setZones([]);
    } finally {
      if (
        !controller.signal.aborted &&
        activeCameraIdRef.current === cameraId &&
        zoneReqSeqRef.current === seq
      ) {
        setLoadingZones(false);
      }
    }
  }, []);

  // Capture a single live reference frame from MJPEG stream with abort + sequence guard
  const captureSnapshotFromStream = useCallback(async (cameraId: string) => {
    frameAbortRef.current?.abort();
    frameAbortRef.current = null;

    if (!cameraId) {
      setCapturingFrame(false);
      return;
    }

    const controller = new AbortController();
    frameAbortRef.current = controller;
    const seq = ++frameReqSeqRef.current;
    setCapturingFrame(true);

    const timeoutId = window.setTimeout(() => controller.abort(), 5000);
    const unregister = registerLogoutCleanup(() => controller.abort());

    const isStale = () =>
      controller.signal.aborted ||
      activeCameraIdRef.current !== cameraId ||
      frameReqSeqRef.current !== seq;

    try {
      const response = await fetchAuthorized(`/api/cameras/${cameraId}/stream/mjpeg`, {
        method: 'GET',
        signal: controller.signal,
      });
      if (isStale()) return;

      if (!response.ok || !response.body) {
        if (!isStale()) {
          if (frameUrlRef.current) {
            URL.revokeObjectURL(frameUrlRef.current);
            frameUrlRef.current = null;
          }
          setFrameUrl(null);
        }
        return;
      }

      const reader = response.body.getReader();
      let buffer = new Uint8Array(0);

      while (!isStale()) {
        const { done, value } = await reader.read();
        if (done || !value || isStale()) break;

        const merged = new Uint8Array(buffer.length + value.length);
        merged.set(buffer, 0);
        merged.set(value, buffer.length);
        buffer = merged;

        const soi = findJpegMarkers(buffer, 0xff, 0xd8, 0);
        if (soi >= 0) {
          const eoi = findJpegMarkers(buffer, 0xff, 0xd9, soi + 2);
          if (eoi >= 0) {
            const jpeg = buffer.slice(soi, eoi + 2);
            const blob = new Blob([jpeg], { type: 'image/jpeg' });
            const nextUrl = URL.createObjectURL(blob);
            if (isStale()) {
              URL.revokeObjectURL(nextUrl);
              break;
            }
            if (frameUrlRef.current) URL.revokeObjectURL(frameUrlRef.current);
            frameUrlRef.current = nextUrl;
            setFrameUrl(nextUrl);
            controller.abort();
            break;
          }
        }
        if (buffer.length > 3 * 1024 * 1024) break;
      }
    } catch {
      // Stream unavailable/stopped or aborted on camera switch -> ignore stale errors
    } finally {
      window.clearTimeout(timeoutId);
      unregister();
      if (activeCameraIdRef.current === cameraId && frameReqSeqRef.current === seq) {
        setCapturingFrame(false);
      }
    }
  }, []);

  // Immediately clear stale camera state & abort previous requests on camera change
  useEffect(() => {
    activeCameraIdRef.current = selectedCameraId;
    zoneAbortRef.current?.abort();
    frameAbortRef.current?.abort();
    zoneReqSeqRef.current += 1;
    frameReqSeqRef.current += 1;

    setZones([]);
    if (frameUrlRef.current) {
      URL.revokeObjectURL(frameUrlRef.current);
      frameUrlRef.current = null;
    }
    setFrameUrl(null);
    setEditingZoneId(null);
    setZoneName('');
    setZoneIsActive(true);
    setPoints([]);
    setIsClosed(false);
    setValidationErrors([]);
    setAiSyncBanner(null);

    if (selectedCameraId) {
      void loadZones(selectedCameraId);
      void captureSnapshotFromStream(selectedCameraId);
    } else {
      setLoadingZones(false);
      setCapturingFrame(false);
    }

    return () => {
      zoneAbortRef.current?.abort();
      frameAbortRef.current?.abort();
    };
  }, [selectedCameraId, loadZones, captureSnapshotFromStream]);

  useEffect(() => {
    return () => {
      zoneAbortRef.current?.abort();
      frameAbortRef.current?.abort();
      if (frameUrlRef.current) {
        URL.revokeObjectURL(frameUrlRef.current);
      }
    };
  }, []);

  const startNewZone = () => {
    setEditingZoneId(null);
    setZoneName('');
    setZoneIsActive(true);
    setPoints([]);
    setIsClosed(false);
    setValidationErrors([]);
  };

  const startEditZone = (zone: DangerZoneDto) => {
    setEditingZoneId(zone.id);
    setZoneName(zone.name);
    setZoneIsActive(zone.isActive);
    setPoints(zone.polygon.map((p) => ({ x: p.x, y: p.y })));
    setIsClosed(zone.polygon.length >= 3);
    setValidationErrors([]);
  };

  const handleSaveZone = async () => {
    if (!selectedCameraId) return;
    setValidationErrors([]);
    setAiSyncBanner(null);

    if (!zoneName.trim()) {
      setValidationErrors(['Bölge adı zorunludur.']);
      return;
    }
    if (points.length < 3) {
      setValidationErrors(['Geçerli bir çokgen için en az 3 köşe noktası gereklidir.']);
      return;
    }

    setIsSaving(true);
    try {
      if (editingZoneId) {
        const res = await dangerZonesApi.update(editingZoneId, {
          name: zoneName.trim(),
          polygon: points,
          isActive: zoneIsActive,
        });
        setAiSyncBanner(res.aiSync.status ? res.aiSync : { status: 'synced', message: null });
      } else {
        const res = await dangerZonesApi.create(selectedCameraId, {
          cameraId: selectedCameraId,
          name: zoneName.trim(),
          polygon: points,
          isActive: zoneIsActive,
        });
        setAiSyncBanner(res.aiSync.status ? res.aiSync : { status: 'synced', message: null });
      }
      await loadZones(selectedCameraId);
      startNewZone();
    } catch (err) {
      if (err instanceof ApiError) {
        setValidationErrors(err.allErrorMessages);
      } else {
        setValidationErrors(['Tehlikeli bölge kaydedilirken beklenmeyen bir hata oluştu.']);
      }
    } finally {
      setIsSaving(false);
    }
  };

  const handleToggleActive = async (zone: DangerZoneDto) => {
    setValidationErrors([]);
    setAiSyncBanner(null);
    try {
      const res = await dangerZonesApi.update(zone.id, {
        name: zone.name,
        polygon: zone.polygon,
        isActive: !zone.isActive,
      });
      setAiSyncBanner(res.aiSync.status ? res.aiSync : { status: 'synced', message: null });
      await loadZones(selectedCameraId);
    } catch (err) {
      if (err instanceof ApiError) {
        setValidationErrors(err.allErrorMessages);
      }
    }
  };

  const handleDeleteZone = async (zone: DangerZoneDto) => {
    if (!window.confirm(`"${zone.name}" tehlikeli bölgesini silmek istediğinize emin misiniz?`)) {
      return;
    }
    setValidationErrors([]);
    setAiSyncBanner(null);
    try {
      const res = await dangerZonesApi.delete(zone.id);
      setAiSyncBanner(res.aiSync.status ? res.aiSync : { status: 'synced', message: null });
      if (editingZoneId === zone.id) startNewZone();
      await loadZones(selectedCameraId);
    } catch (err) {
      if (err instanceof ApiError) {
        setValidationErrors(err.allErrorMessages);
      }
    }
  };

  const handleRetryAiSync = async () => {
    if (!selectedCameraId) return;
    setRetryingSync(true);
    try {
      const res = await dangerZonesApi.syncAi(selectedCameraId);
      setAiSyncBanner(res.aiSync.status ? res.aiSync : { status: 'synced', message: null });
    } catch (err) {
      if (err instanceof ApiError) {
        setAiSyncBanner({ status: 'failed', message: err.message });
      } else {
        setAiSyncBanner({ status: 'failed', message: 'AI servisiyle eşitleme başarısız oldu.' });
      }
    } finally {
      setRetryingSync(false);
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-slate-900 sm:text-2xl">Tehlikeli Bölge Editörü</h1>
          <p className="mt-1 text-sm text-slate-500">
            Kameralar için normalize [0, 1] çokgen tehlikeli bölgeleri çizin ve AI işleyicisiyle eşitleyin.
          </p>
        </div>

        <button
          type="button"
          disabled={!selectedCameraId || capturingFrame}
          onClick={() => void captureSnapshotFromStream(selectedCameraId)}
          className="inline-flex items-center gap-2 self-start rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-50 disabled:opacity-50 sm:self-auto"
        >
          <Camera className="h-4 w-4" />
          {capturingFrame ? 'Kare Alınıyor...' : 'Referans Kareyi Yenile'}
        </button>
      </div>

      {/* Site & Camera Selectors */}
      <div className="grid grid-cols-1 gap-4 rounded-xl border border-slate-200 bg-white p-4 shadow-2xs sm:grid-cols-2">
        <div>
          <label className="mb-1 block text-xs font-semibold text-slate-600">Tesis</label>
          <select
            value={selectedSiteId}
            onChange={(e) => setSelectedSiteId(e.target.value)}
            className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:outline-none"
          >
            {sites.length === 0 ? (
              <option value="">Tesis bulunamadı</option>
            ) : (
              sites.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name}
                </option>
              ))
            )}
          </select>
        </div>

        <div>
          <label className="mb-1 block text-xs font-semibold text-slate-600">Kamera</label>
          <select
            value={selectedCameraId}
            onChange={(e) => setSelectedCameraId(e.target.value)}
            disabled={cameras.length === 0}
            className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:outline-none disabled:bg-slate-100"
          >
            {cameras.length === 0 ? (
              <option value="">Kamera bulunamadı</option>
            ) : (
              cameras.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))
            )}
          </select>
        </div>
      </div>

      {/* AI Sync Feedback Banner */}
      {aiSyncBanner?.status === 'synced' && (
        <div className="flex items-center gap-2.5 rounded-xl border border-emerald-200 bg-emerald-50 px-4 py-3 text-xs font-medium text-emerald-800">
          <CheckCircle2 className="h-4.5 w-4.5 shrink-0 text-emerald-600" />
          <span>Bölge veritabanına kaydedildi ve çalışan AI kamerasına uygulandı.</span>
        </div>
      )}

      {aiSyncBanner?.status === 'not_running' && (
        <div className="flex items-center gap-2.5 rounded-xl border border-slate-200 bg-slate-100 px-4 py-3 text-xs font-medium text-slate-700">
          <Info className="h-4.5 w-4.5 shrink-0 text-slate-500" />
          <span>Bölge veritabanına kaydedildi (AI kamera işleyicisi şu an çalışmıyor).</span>
        </div>
      )}

      {aiSyncBanner?.status === 'failed' && (
        <div className="flex flex-col gap-3 rounded-xl border border-amber-300 bg-amber-50 px-4 py-3 sm:flex-row sm:items-center sm:justify-between">
          <div className="flex items-start gap-2.5 text-xs font-medium text-amber-900">
            <AlertTriangle className="mt-0.5 h-4.5 w-4.5 shrink-0 text-amber-600" />
            <div>
              <p className="font-semibold">
                Bölge veritabanına kaydedildi, ancak çalışan AI kamerasına uygulanamadı.
              </p>
              {aiSyncBanner.message && (
                <p className="mt-0.5 text-amber-800">{aiSyncBanner.message}</p>
              )}
            </div>
          </div>
          <button
            type="button"
            disabled={retryingSync}
            onClick={handleRetryAiSync}
            className="inline-flex shrink-0 items-center gap-1.5 rounded-lg bg-amber-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-amber-700 disabled:opacity-50"
          >
            <RefreshCw className={`h-3.5 w-3.5 ${retryingSync ? 'animate-spin' : ''}`} />
            AI ile Eşitlemeyi Tekrar Dene
          </button>
        </div>
      )}

      {/* Validation ProblemDetails Errors */}
      {validationErrors.length > 0 && (
        <div className="rounded-xl border border-red-200 bg-red-50 p-4 text-xs text-red-700">
          <p className="font-semibold">Doğrulama Hatası:</p>
          <ul className="mt-1.5 list-disc space-y-1 pl-4">
            {validationErrors.map((msg, idx) => (
              <li key={idx}>{msg}</li>
            ))}
          </ul>
        </div>
      )}

      {/* Workspace Grid */}
      <div className="grid grid-cols-1 gap-6 xl:grid-cols-3">
        {/* Polygon Canvas Column */}
        <div className="space-y-4 rounded-xl border border-slate-200 bg-white p-4 shadow-2xs xl:col-span-2">
          <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
            <div className="sm:col-span-2">
              <label className="mb-1 block text-xs font-semibold text-slate-600">
                {editingZoneId ? 'Bölge Adı (Düzenleniyor)' : 'Yeni Bölge Adı'}
              </label>
              <input
                type="text"
                value={zoneName}
                onChange={(e) => setZoneName(e.target.value)}
                placeholder="Örn: Pres Makinesi Güvenlik Alanı"
                className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:outline-none"
              />
            </div>

            <div className="flex items-end">
              <label className="flex w-full cursor-pointer items-center justify-between rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-xs font-semibold text-slate-700">
                <span>Bölge Aktif</span>
                <input
                  type="checkbox"
                  checked={zoneIsActive}
                  onChange={(e) => setZoneIsActive(e.target.checked)}
                  className="h-4 w-4 rounded border-slate-300 text-amber-500 focus:ring-amber-500"
                />
              </label>
            </div>
          </div>

          <PolygonCanvas
            frameUrl={frameUrl}
            points={points}
            isClosed={isClosed}
            existingZones={zones}
            editingZoneId={editingZoneId}
            onPointsChange={setPoints}
            onClosedChange={setIsClosed}
            onSave={() => void handleSaveZone()}
            isSaving={isSaving}
          />
        </div>

        {/* Zones List Column */}
        <div className="flex flex-col rounded-xl border border-slate-200 bg-white shadow-2xs">
          <div className="flex items-center justify-between border-b border-slate-200 px-4 py-3.5">
            <h2 className="text-sm font-bold text-slate-900">
              Tanımlı Bölgeler ({zones.length})
            </h2>
            <button
              type="button"
              onClick={startNewZone}
              className="inline-flex items-center gap-1 rounded-lg bg-slate-900 px-2.5 py-1.5 text-xs font-semibold text-white hover:bg-slate-800"
            >
              <Plus className="h-3.5 w-3.5" />
              Yeni Bölge
            </button>
          </div>

          <div className="flex-1 divide-y divide-slate-100 overflow-y-auto">
            {loadingZones ? (
              <div className="p-6 text-center text-xs text-slate-500">Bölgeler yükleniyor...</div>
            ) : zones.length === 0 ? (
              <div className="p-6 text-center text-xs text-slate-500">
                Bu kamera için henüz tehlikeli bölge tanımlanmamış.
              </div>
            ) : (
              zones.map((zone) => (
                <div
                  key={zone.id}
                  className={`p-4 transition-colors ${
                    editingZoneId === zone.id ? 'bg-amber-50/70' : 'hover:bg-slate-50'
                  }`}
                >
                  <div className="flex items-start justify-between gap-2">
                    <div>
                      <p className="text-sm font-semibold text-slate-900">{zone.name}</p>
                      <p className="mt-0.5 text-xs text-slate-500">
                        {zone.polygon.length} köşe noktası
                      </p>
                    </div>
                    <span
                      className={`inline-flex items-center rounded-full px-2 py-0.5 text-[11px] font-semibold ${
                        zone.isActive
                          ? 'bg-emerald-100 text-emerald-800'
                          : 'bg-slate-200 text-slate-600'
                      }`}
                    >
                      {zone.isActive ? 'Aktif' : 'Pasif'}
                    </span>
                  </div>

                  <div className="mt-3 flex flex-wrap items-center gap-2">
                    <button
                      type="button"
                      onClick={() => startEditZone(zone)}
                      className="inline-flex items-center gap-1 rounded-md border border-slate-200 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-100"
                    >
                      <Edit3 className="h-3 w-3" />
                      Düzenle
                    </button>
                    <button
                      type="button"
                      onClick={() => void handleToggleActive(zone)}
                      className="inline-flex items-center gap-1 rounded-md border border-slate-200 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-100"
                    >
                      <Power className="h-3 w-3" />
                      {zone.isActive ? 'Pasif Yap' : 'Aktif Yap'}
                    </button>
                    <button
                      type="button"
                      onClick={() => void handleDeleteZone(zone)}
                      className="inline-flex items-center gap-1 rounded-md border border-red-200 bg-white px-2.5 py-1 text-xs font-medium text-red-600 hover:bg-red-50"
                    >
                      <Trash2 className="h-3 w-3" />
                      Sil
                    </button>
                  </div>
                </div>
              ))
            )}
          </div>
        </div>
      </div>
    </div>
  );
};
