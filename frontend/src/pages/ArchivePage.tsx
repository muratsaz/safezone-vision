import React, { useCallback, useEffect, useState } from 'react';
import {
  ChevronLeft,
  ChevronRight,
  Eye,
  Filter,
  RotateCcw,
} from 'lucide-react';
import { camerasApi, sitesApi, violationsApi } from '../api/endpoints';
import { ViolationDetailModal } from '../components/ViolationDetailModal';
import type {
  CameraDto,
  PagedResult,
  SiteDto,
  ViolationEventDto,
  ViolationStatus,
  ViolationType,
} from '../types/api';
import {
  formatDateTimeTr,
  formatModelScore,
  getViolationStatusBadgeClass,
  getViolationStatusLabel,
  getViolationTypeBadgeClass,
  getViolationTypeLabel,
} from '../utils/labels';

const PAGE_SIZE = 15;

export const ArchivePage: React.FC = () => {
  const [sites, setSites] = useState<SiteDto[]>([]);
  const [cameras, setCameras] = useState<CameraDto[]>([]);

  // Filter state
  const [siteId, setSiteId] = useState('');
  const [cameraId, setCameraId] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [violationType, setViolationType] = useState<ViolationType | ''>('');
  const [status, setStatus] = useState<ViolationStatus | ''>('');
  const [page, setPage] = useState(1);

  const [data, setData] = useState<PagedResult<ViolationEventDto> | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [selectedViolation, setSelectedViolation] = useState<ViolationEventDto | null>(null);

  useEffect(() => {
    sitesApi.getAll(true).then(setSites).catch(() => setSites([]));
  }, []);

  useEffect(() => {
    camerasApi
      .getAll({ siteId: siteId || undefined, includeInactive: true })
      .then((list) => {
        setCameras(list);
        if (cameraId && !list.some((c) => c.id === cameraId)) {
          setCameraId('');
        }
      })
      .catch(() => setCameras([]));
  }, [siteId, cameraId]);

  const loadViolations = useCallback(
    async (signal?: AbortSignal) => {
      setLoading(true);
      setError(null);
      try {
        const fromUtc = fromDate ? new Date(`${fromDate}T00:00:00Z`).toISOString() : undefined;
        const toUtc = toDate ? new Date(`${toDate}T23:59:59Z`).toISOString() : undefined;

        const result = await violationsApi.getPaged(
          {
            siteId: siteId || undefined,
            cameraId: cameraId || undefined,
            violationType: violationType || undefined,
            status: status || undefined,
            fromUtc,
            toUtc,
            page,
            pageSize: PAGE_SIZE,
          },
          signal
        );
        setData(result);
      } catch (err) {
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setError('İhlal kayıtları yüklenemedi.');
      } finally {
        if (!signal?.aborted) {
          setLoading(false);
        }
      }
    },
    [siteId, cameraId, fromDate, toDate, violationType, status, page]
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadViolations(controller.signal);
    return () => controller.abort();
  }, [loadViolations]);

  const handleResetFilters = () => {
    setSiteId('');
    setCameraId('');
    setFromDate('');
    setToDate('');
    setViolationType('');
    setStatus('');
    setPage(1);
  };

  const totalPages = data?.totalPages ?? 1;
  const totalCount = data?.totalCount ?? 0;

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-xl font-bold text-slate-900 sm:text-2xl">İhlal Arşivi</h1>
        <p className="mt-1 text-sm text-slate-500">
          Geçmiş İSG ihlallerini filtreleyin, kanıt görüntülerini inceleyin ve değerlendirme durumlarını yönetin.
        </p>
      </div>

      {/* Filters */}
      <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-2xs">
        <div className="mb-3 flex items-center justify-between">
          <div className="flex items-center gap-2 text-xs font-semibold tracking-wider text-slate-600 uppercase">
            <Filter className="h-3.5 w-3.5" />
            <span>Filtreler</span>
          </div>
          <button
            type="button"
            onClick={handleResetFilters}
            className="inline-flex items-center gap-1 text-xs font-medium text-slate-500 hover:text-slate-800"
          >
            <RotateCcw className="h-3.5 w-3.5" />
            Temizle
          </button>
        </div>

        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-6">
          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Tesis</label>
            <select
              value={siteId}
              onChange={(e) => {
                setSiteId(e.target.value);
                setCameraId('');
                setPage(1);
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tüm Tesisler</option>
              {sites.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name}
                </option>
              ))}
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Kamera</label>
            <select
              value={cameraId}
              onChange={(e) => {
                setCameraId(e.target.value);
                setPage(1);
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tüm Kameralar</option>
              {cameras.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Başlangıç Tarihi</label>
            <input
              type="date"
              value={fromDate}
              onChange={(e) => {
                setFromDate(e.target.value);
                setPage(1);
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            />
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Bitiş Tarihi</label>
            <input
              type="date"
              value={toDate}
              onChange={(e) => {
                setToDate(e.target.value);
                setPage(1);
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            />
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">İhlal Türü</label>
            <select
              value={violationType}
              onChange={(e) => {
                setViolationType(e.target.value as ViolationType | '');
                setPage(1);
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tümü</option>
              <option value="NoHelmet">Baret Eksik</option>
              <option value="NoVest">Yelek Eksik</option>
              <option value="DangerZoneEntry">Tehlikeli Bölge Girişi</option>
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Durum</label>
            <select
              value={status}
              onChange={(e) => {
                setStatus(e.target.value as ViolationStatus | '');
                setPage(1);
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tümü</option>
              <option value="New">Yeni</option>
              <option value="Reviewed">İncelendi</option>
              <option value="Resolved">Çözüldü</option>
              <option value="FalsePositive">Yanlış Alarm</option>
            </select>
          </div>
        </div>
      </div>

      {/* Table */}
      <div className="overflow-hidden rounded-xl border border-slate-200 bg-white shadow-2xs">
        {error ? (
          <div className="p-8 text-center text-sm text-red-600">{error}</div>
        ) : loading ? (
          <div className="p-10 text-center text-sm text-slate-500">Kayıtlar yükleniyor...</div>
        ) : !data || data.items.length === 0 ? (
          <div className="p-10 text-center text-sm text-slate-500">
            Seçili filtrelere uygun ihlal kaydı bulunamadı.
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="min-w-full divide-y divide-slate-200 text-left text-xs sm:text-sm">
              <thead className="bg-slate-50 text-xs font-semibold text-slate-600 uppercase">
                <tr>
                  <th className="px-4 py-3">Tarih / Saat</th>
                  <th className="px-4 py-3">Kamera</th>
                  <th className="px-4 py-3">İhlal Türü</th>
                  <th className="px-4 py-3">Tehlikeli Bölge</th>
                  <th className="px-4 py-3">Skor</th>
                  <th className="px-4 py-3">Durum</th>
                  <th className="px-4 py-3">İnceleyen</th>
                  <th className="px-4 py-3 text-right">İşlem</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-100 bg-white">
                {data.items.map((row) => (
                  <tr
                    key={row.id}
                    onClick={() => setSelectedViolation(row)}
                    className="cursor-pointer transition-colors hover:bg-slate-50"
                  >
                    <td className="px-4 py-3 whitespace-nowrap text-slate-700">
                      {formatDateTimeTr(row.occurredAtUtc)}
                    </td>
                    <td className="px-4 py-3 font-medium text-slate-900">
                      {row.cameraName}
                      {row.cameraIsDeleted && (
                        <span className="ml-1.5 rounded bg-slate-200 px-1.5 py-0.5 text-[10px] font-semibold text-slate-700">
                          (Silinmiş)
                        </span>
                      )}
                    </td>
                    <td className="px-4 py-3 whitespace-nowrap">
                      <span
                        className={`inline-flex items-center rounded-full border px-2.5 py-0.5 text-xs font-semibold ${getViolationTypeBadgeClass(row.violationType)}`}
                      >
                        {getViolationTypeLabel(row.violationType)}
                      </span>
                    </td>
                    <td className="px-4 py-3 text-slate-600">
                      {row.dangerZoneName ? (
                        <>
                          {row.dangerZoneName}
                          {row.dangerZoneIsDeleted && (
                            <span className="ml-1 text-[10px] text-slate-400">(Silinmiş)</span>
                          )}
                        </>
                      ) : (
                        '—'
                      )}
                    </td>
                    <td className="px-4 py-3 whitespace-nowrap font-mono text-xs text-slate-700">
                      {formatModelScore(row.violationType, row.modelScore)}
                    </td>
                    <td className="px-4 py-3 whitespace-nowrap">
                      <span
                        className={`inline-flex items-center rounded-full border px-2.5 py-0.5 text-xs font-semibold ${getViolationStatusBadgeClass(row.status)}`}
                      >
                        {getViolationStatusLabel(row.status)}
                      </span>
                    </td>
                    <td className="px-4 py-3 text-slate-600">
                      {row.reviewedByUserName ?? '—'}
                    </td>
                    <td className="px-4 py-3 text-right">
                      <button
                        type="button"
                        onClick={(e) => {
                          e.stopPropagation();
                          setSelectedViolation(row);
                        }}
                        className="inline-flex items-center gap-1 rounded-lg border border-slate-200 bg-white px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-100"
                      >
                        <Eye className="h-3.5 w-3.5" />
                        İncele
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {/* Pagination */}
        <div className="flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 bg-slate-50 px-4 py-3 text-xs text-slate-600">
          <div>
            Toplam <strong>{totalCount}</strong> kayıt • Sayfa{' '}
            <strong>{page}</strong> / <strong>{Math.max(1, totalPages)}</strong>
          </div>
          <div className="flex items-center gap-2">
            <button
              type="button"
              disabled={page <= 1 || loading}
              onClick={() => setPage((p) => Math.max(1, p - 1))}
              className="inline-flex items-center gap-1 rounded-lg border border-slate-300 bg-white px-3 py-1.5 font-medium text-slate-700 hover:bg-slate-100 disabled:cursor-not-allowed disabled:opacity-50"
            >
              <ChevronLeft className="h-3.5 w-3.5" />
              Önceki
            </button>
            <button
              type="button"
              disabled={page >= totalPages || loading}
              onClick={() => setPage((p) => p + 1)}
              className="inline-flex items-center gap-1 rounded-lg border border-slate-300 bg-white px-3 py-1.5 font-medium text-slate-700 hover:bg-slate-100 disabled:cursor-not-allowed disabled:opacity-50"
            >
              Sonraki
              <ChevronRight className="h-3.5 w-3.5" />
            </button>
          </div>
        </div>
      </div>

      {/* Modal */}
      <ViolationDetailModal
        violation={selectedViolation}
        onClose={() => setSelectedViolation(null)}
        onUpdated={(updated) => {
          setSelectedViolation(updated);
          setData((prev) =>
            prev
              ? {
                  ...prev,
                  items: prev.items.map((item) => (item.id === updated.id ? updated : item)),
                }
              : prev
          );
        }}
      />
    </div>
  );
};
