import React, { useEffect, useState } from 'react';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Legend,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import { Download, FileSpreadsheet, FileText, Loader2 } from 'lucide-react';
import { camerasApi, sitesApi, violationsApi } from '../api/endpoints';
import { useAuth } from '../auth/AuthContext';
import type {
  CameraDto,
  CameraViolationSummaryDto,
  SiteDto,
  ViolationStatus,
  ViolationTrendBucketDto,
  ViolationType,
} from '../types/api';
import { formatShortDateTr } from '../utils/labels';
import { exportViolationsCsv, exportViolationsPdf } from '../utils/reportExport';

export const AnalyticsPage: React.FC = () => {
  const { canExportReports } = useAuth();

  const [sites, setSites] = useState<SiteDto[]>([]);
  const [cameras, setCameras] = useState<CameraDto[]>([]);

  const [siteId, setSiteId] = useState('');
  const [cameraId, setCameraId] = useState('');
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [violationType, setViolationType] = useState<ViolationType | ''>('');
  const [status, setStatus] = useState<ViolationStatus | ''>('');
  const [granularity, setGranularity] = useState<'daily' | 'weekly'>('daily');

  const [trends, setTrends] = useState<ViolationTrendBucketDto[]>([]);
  const [cameraSummaries, setCameraSummaries] = useState<CameraViolationSummaryDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [exportingCsv, setExportingCsv] = useState(false);
  const [exportingPdf, setExportingPdf] = useState(false);
  const [exportMessage, setExportMessage] = useState<string | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);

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

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);

    const fromUtc = fromDate ? new Date(`${fromDate}T00:00:00Z`).toISOString() : undefined;
    const toUtc = toDate ? new Date(`${toDate}T23:59:59Z`).toISOString() : undefined;
    const commonFilters = {
      fromUtc,
      toUtc,
      siteId: siteId || undefined,
      cameraId: cameraId || undefined,
      violationType: violationType || undefined,
      status: status || undefined,
    };

    Promise.all([
      violationsApi.getTrends({ ...commonFilters, granularity }, controller.signal),
      violationsApi.getSummaryByCamera(commonFilters, controller.signal),
    ])
      .then(([trendData, camData]) => {
        if (controller.signal.aborted) return;
        setTrends(trendData);
        setCameraSummaries(camData);
      })
      .catch(() => {
        if (!controller.signal.aborted) setError('Analitik verileri yüklenemedi.');
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });

    return () => {
      controller.abort();
    };
  }, [siteId, cameraId, fromDate, toDate, violationType, status, granularity]);

  const displayedCameraSummaries = cameraSummaries;

  const totalViolations = trends.reduce((acc, b) => acc + b.totalCount, 0);
  const totalNoHelmet = trends.reduce((acc, b) => acc + b.noHelmetCount, 0);
  const totalNoVest = trends.reduce((acc, b) => acc + b.noVestCount, 0);
  const totalDangerZone = trends.reduce((acc, b) => acc + b.dangerZoneEntryCount, 0);

  const trendChartData = trends.map((b) => ({
    label: formatShortDateTr(b.bucketStartUtc),
    noHelmet: b.noHelmetCount,
    noVest: b.noVestCount,
    dangerZone: b.dangerZoneEntryCount,
    total: b.totalCount,
  }));

  const cameraChartData = displayedCameraSummaries.map((c) => ({
    name: c.cameraIsDeleted ? `${c.cameraName} (Silinmiş)` : c.cameraName,
    Yeni: c.newCount,
    İncelendi: c.reviewedCount,
    Çözüldü: c.resolvedCount,
    'Yanlış Alarm': c.falsePositiveCount,
  }));

  const buildExportArgs = () => {
    const fromUtc = fromDate ? new Date(`${fromDate}T00:00:00Z`).toISOString() : undefined;
    const toUtc = toDate ? new Date(`${toDate}T23:59:59Z`).toISOString() : undefined;
    const selectedSiteName = sites.find((s) => s.id === siteId)?.name;
    const selectedCameraName = cameras.find((c) => c.id === cameraId)?.name;

    return {
      filters: {
        siteId: siteId || undefined,
        cameraId: cameraId || undefined,
        violationType: violationType || undefined,
        status: status || undefined,
        fromUtc,
        toUtc,
      },
      summary: {
        siteName: selectedSiteName,
        cameraName: selectedCameraName,
        fromDate: fromDate || undefined,
        toDate: toDate || undefined,
        violationType: violationType || undefined,
        status: status || undefined,
      },
    };
  };

  const handleExportCsv = async () => {
    setExportingCsv(true);
    setExportMessage(null);
    setExportError(null);
    try {
      const { filters, summary } = buildExportArgs();
      const count = await exportViolationsCsv(filters, summary);
      setExportMessage(`CSV raporu başarıyla indirildi (${count} kayıt).`);
    } catch (err) {
      setExportError(
        err instanceof Error ? err.message : 'CSV raporu oluşturulurken hata oluştu.'
      );
    } finally {
      setExportingCsv(false);
    }
  };

  const handleExportPdf = async () => {
    setExportingPdf(true);
    setExportMessage(null);
    setExportError(null);
    try {
      const { filters, summary } = buildExportArgs();
      const count = await exportViolationsPdf(filters, summary);
      setExportMessage(`PDF İSG raporu başarıyla indirildi (${count} kayıt).`);
    } catch (err) {
      setExportError(
        err instanceof Error ? err.message : 'PDF raporu oluşturulurken hata oluştu.'
      );
    } finally {
      setExportingPdf(false);
    }
  };

  return (
    <div className="space-y-6">
      {/* Header + Export Buttons */}
      <div className="flex flex-col gap-4 sm:flex-row sm:items-center sm:justify-between">
        <div>
          <h1 className="text-xl font-bold text-slate-900 sm:text-2xl">Analitik & Raporlar</h1>
          <p className="mt-1 text-sm text-slate-500">
            Zaman bazlı ihlal eğilimlerini, kamera dağılımlarını inceleyin ve resmi İSG raporları alın.
          </p>
        </div>

        {canExportReports && (
          <div className="flex flex-wrap items-center gap-2">
            <button
              type="button"
              disabled={exportingCsv || exportingPdf}
              onClick={handleExportCsv}
              className="inline-flex items-center gap-2 rounded-lg border border-slate-300 bg-white px-3.5 py-2 text-xs font-semibold text-slate-800 shadow-2xs transition-colors hover:bg-slate-50 disabled:opacity-50"
            >
              {exportingCsv ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <FileSpreadsheet className="h-4 w-4 text-emerald-600" />
              )}
              CSV İndir
            </button>
            <button
              type="button"
              disabled={exportingCsv || exportingPdf}
              onClick={handleExportPdf}
              className="inline-flex items-center gap-2 rounded-lg bg-[#0f172a] px-3.5 py-2 text-xs font-semibold text-white shadow-2xs transition-colors hover:bg-slate-800 disabled:opacity-50"
            >
              {exportingPdf ? (
                <Loader2 className="h-4 w-4 animate-spin" />
              ) : (
                <FileText className="h-4 w-4 text-amber-400" />
              )}
              PDF İSG Raporu İndir
            </button>
          </div>
        )}
      </div>

      {exportMessage && (
        <div className="flex items-center gap-2 rounded-lg border border-sky-200 bg-sky-50 px-4 py-2.5 text-xs font-medium text-sky-800">
          <Download className="h-4 w-4 shrink-0" />
          <span>{exportMessage}</span>
        </div>
      )}

      {exportError && (
        <div className="rounded-lg border border-amber-300 bg-amber-50 px-4 py-2.5 text-xs font-medium text-amber-900">
          {exportError}
        </div>
      )}

      {/* Filter Bar */}
      <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-2xs">
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-7">
          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Tesis</label>
            <select
              value={siteId}
              onChange={(e) => {
                setSiteId(e.target.value);
                setCameraId('');
              }}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tümü</option>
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
              onChange={(e) => setCameraId(e.target.value)}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tümü</option>
              {cameras.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Başlangıç</label>
            <input
              type="date"
              value={fromDate}
              onChange={(e) => setFromDate(e.target.value)}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            />
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Bitiş</label>
            <input
              type="date"
              value={toDate}
              onChange={(e) => setToDate(e.target.value)}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            />
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">İhlal Türü</label>
            <select
              value={violationType}
              onChange={(e) => setViolationType(e.target.value as ViolationType | '')}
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
              onChange={(e) => setStatus(e.target.value as ViolationStatus | '')}
              className="w-full rounded-lg border border-slate-300 bg-white px-2.5 py-2 text-xs text-slate-900 focus:border-amber-500 focus:outline-none"
            >
              <option value="">Tümü</option>
              <option value="New">Yeni</option>
              <option value="Reviewed">İncelendi</option>
              <option value="Resolved">Çözüldü</option>
              <option value="FalsePositive">Yanlış Alarm</option>
            </select>
          </div>

          <div>
            <label className="mb-1 block text-xs font-medium text-slate-600">Zaman Aralığı</label>
            <div className="flex rounded-lg border border-slate-300 bg-slate-50 p-0.5">
              <button
                type="button"
                onClick={() => setGranularity('daily')}
                className={`flex-1 rounded-md py-1.5 text-xs font-semibold transition-colors ${
                  granularity === 'daily'
                    ? 'bg-slate-900 text-white'
                    : 'text-slate-600 hover:text-slate-900'
                }`}
              >
                Günlük
              </button>
              <button
                type="button"
                onClick={() => setGranularity('weekly')}
                className={`flex-1 rounded-md py-1.5 text-xs font-semibold transition-colors ${
                  granularity === 'weekly'
                    ? 'bg-slate-900 text-white'
                    : 'text-slate-600 hover:text-slate-900'
                }`}
              >
                Haftalık
              </button>
            </div>
          </div>
        </div>
      </div>

      {/* KPI Cards */}
      <div className="grid grid-cols-2 gap-4 lg:grid-cols-4">
        <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-2xs">
          <p className="text-xs font-medium text-slate-500">Toplam İhlal</p>
          <p className="mt-1 text-2xl font-bold text-slate-900">{totalViolations}</p>
        </div>
        <div className="rounded-xl border border-amber-200 bg-amber-50/50 p-4 shadow-2xs">
          <p className="text-xs font-medium text-amber-800">Baret Eksik</p>
          <p className="mt-1 text-2xl font-bold text-amber-900">{totalNoHelmet}</p>
        </div>
        <div className="rounded-xl border border-orange-200 bg-orange-50/50 p-4 shadow-2xs">
          <p className="text-xs font-medium text-orange-800">Yelek Eksik</p>
          <p className="mt-1 text-2xl font-bold text-orange-900">{totalNoVest}</p>
        </div>
        <div className="rounded-xl border border-rose-200 bg-rose-50/50 p-4 shadow-2xs">
          <p className="text-xs font-medium text-rose-800">Tehlikeli Bölge Girişi</p>
          <p className="mt-1 text-2xl font-bold text-rose-900">{totalDangerZone}</p>
        </div>
      </div>

      {error ? (
        <div className="rounded-xl border border-red-200 bg-red-50 p-6 text-center text-sm text-red-700">
          {error}
        </div>
      ) : loading ? (
        <div className="rounded-xl border border-slate-200 bg-white p-12 text-center text-sm text-slate-500">
          Grafikler yükleniyor...
        </div>
      ) : (
        <div className="grid grid-cols-1 gap-6 lg:grid-cols-2">
          {/* Trend Chart */}
          <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-2xs">
            <h2 className="mb-4 text-sm font-bold text-slate-900">
              İhlal Eğilimleri ({granularity === 'daily' ? 'Günlük' : 'Haftalık'})
            </h2>
            {trendChartData.length === 0 ? (
              <div className="flex h-72 items-center justify-center text-xs text-slate-500">
                Seçili aralıkta trend verisi bulunamadı.
              </div>
            ) : (
              <div className="h-72 w-full">
                <ResponsiveContainer width="100%" height="100%">
                  <BarChart data={trendChartData}>
                    <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                    <XAxis dataKey="label" tick={{ fontSize: 11 }} />
                    <YAxis allowDecimals={false} tick={{ fontSize: 11 }} />
                    <Tooltip />
                    <Legend wrapperStyle={{ fontSize: 12 }} />
                    <Bar dataKey="noHelmet" name="Baret Eksik" stackId="a" fill="#f59e0b" />
                    <Bar dataKey="noVest" name="Yelek Eksik" stackId="a" fill="#f97316" />
                    <Bar
                      dataKey="dangerZone"
                      name="Tehlikeli Bölge Girişi"
                      stackId="a"
                      fill="#e11d48"
                    />
                  </BarChart>
                </ResponsiveContainer>
              </div>
            )}
          </div>

          {/* By-Camera Chart */}
          <div className="rounded-xl border border-slate-200 bg-white p-5 shadow-2xs">
            <h2 className="mb-4 text-sm font-bold text-slate-900">
              Kamera Bazlı İhlal Durumu Dağılımı
            </h2>
            {cameraChartData.length === 0 ? (
              <div className="flex h-72 items-center justify-center text-xs text-slate-500">
                Seçili aralıkta kamera özeti bulunamadı.
              </div>
            ) : (
              <div className="h-72 w-full">
                <ResponsiveContainer width="100%" height="100%">
                  <BarChart data={cameraChartData}>
                    <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                    <XAxis dataKey="name" tick={{ fontSize: 11 }} />
                    <YAxis allowDecimals={false} tick={{ fontSize: 11 }} />
                    <Tooltip />
                    <Legend wrapperStyle={{ fontSize: 12 }} />
                    <Bar dataKey="Yeni" stackId="s" fill="#ef4444" />
                    <Bar dataKey="İncelendi" stackId="s" fill="#0ea5e9" />
                    <Bar dataKey="Çözüldü" stackId="s" fill="#10b981" />
                    <Bar dataKey="Yanlış Alarm" stackId="s" fill="#94a3b8" />
                  </BarChart>
                </ResponsiveContainer>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
};
