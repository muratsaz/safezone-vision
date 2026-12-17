import React, { useEffect, useState } from 'react';
import {
  CheckCircle2,
  ImageOff,
  Loader2,
  Maximize2,
  X,
  ZoomIn,
  ZoomOut,
} from 'lucide-react';
import { violationsApi } from '../api/endpoints';
import { ApiError } from '../api/httpClient';
import { useAuth } from '../auth/AuthContext';
import type { ViolationEventDto, ViolationStatus } from '../types/api';
import {
  formatDateTimeTr,
  formatModelScore,
  getViolationStatusBadgeClass,
  getViolationStatusLabel,
  getViolationTypeBadgeClass,
  getViolationTypeLabel,
} from '../utils/labels';

interface ViolationDetailModalProps {
  violation: ViolationEventDto | null;
  onClose: () => void;
  onUpdated?: (updated: ViolationEventDto) => void;
}

const REVIEW_STATUSES: ViolationStatus[] = ['New', 'Reviewed', 'Resolved', 'FalsePositive'];

export const ViolationDetailModal: React.FC<ViolationDetailModalProps> = ({
  violation,
  onClose,
  onUpdated,
}) => {
  const { canReviewViolations } = useAuth();
  const [evidenceUrl, setEvidenceUrl] = useState<string | null>(null);
  const [evidenceLoading, setEvidenceLoading] = useState(false);
  const [evidenceError, setEvidenceError] = useState<string | null>(null);

  const [lightboxOpen, setLightboxOpen] = useState(false);
  const [lightboxZoom, setLightboxZoom] = useState(1);

  const [status, setStatus] = useState<ViolationStatus>('New');
  const [reviewNotes, setReviewNotes] = useState('');
  const [isSaving, setIsSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);
  const [saveSuccess, setSaveSuccess] = useState<string | null>(null);

  useEffect(() => {
    if (!violation) return;
    setStatus(violation.status);
    setReviewNotes(violation.reviewNotes ?? '');
    setSaveError(null);
    setSaveSuccess(null);
    setLightboxOpen(false);
    setLightboxZoom(1);
  }, [violation]);

  useEffect(() => {
    if (!violation || !violation.hasEvidence) {
      setEvidenceUrl(null);
      setEvidenceLoading(false);
      setEvidenceError(null);
      return;
    }

    const controller = new AbortController();
    let objectUrl: string | null = null;
    setEvidenceLoading(true);
    setEvidenceError(null);

    violationsApi
      .getEvidenceBlob(violation.id, controller.signal)
      .then((blob) => {
        objectUrl = URL.createObjectURL(blob);
        setEvidenceUrl(objectUrl);
      })
      .catch((err) => {
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setEvidenceError('Kanıt görüntüsü yüklenemedi.');
      })
      .finally(() => {
        if (!controller.signal.aborted) {
          setEvidenceLoading(false);
        }
      });

    return () => {
      controller.abort();
      if (objectUrl) {
        URL.revokeObjectURL(objectUrl);
      }
    };
  }, [violation]);

  if (!violation) return null;

  const handleSaveReview = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!canReviewViolations) return;

    setIsSaving(true);
    setSaveError(null);
    setSaveSuccess(null);

    try {
      const updated = await violationsApi.review(violation.id, {
        status,
        reviewNotes: reviewNotes.trim() || null,
      });
      setSaveSuccess('İnceleme başarıyla kaydedildi.');
      onUpdated?.(updated);
    } catch (err) {
      if (err instanceof ApiError) {
        setSaveError(err.allErrorMessages.join(' '));
      } else {
        setSaveError('İnceleme kaydedilirken beklenmeyen bir hata oluştu.');
      }
    } finally {
      setIsSaving(false);
    }
  };

  return (
    <>
      <div
        className="fixed inset-0 z-50 flex items-center justify-center bg-slate-950/70 p-3 sm:p-6"
        onClick={onClose}
      >
        <div
          className="flex max-h-[92vh] w-full max-w-4xl flex-col overflow-hidden rounded-2xl bg-white shadow-2xl"
          onClick={(e) => e.stopPropagation()}
        >
          {/* Header */}
          <div className="flex items-center justify-between border-b border-slate-200 px-5 py-4">
            <div className="flex flex-wrap items-center gap-2.5">
              <h2 className="text-base font-bold text-slate-900 sm:text-lg">İhlal Detayı</h2>
              <span
                className={`inline-flex items-center rounded-full border px-2.5 py-0.5 text-xs font-semibold ${getViolationTypeBadgeClass(violation.violationType)}`}
              >
                {getViolationTypeLabel(violation.violationType)}
              </span>
              <span
                className={`inline-flex items-center rounded-full border px-2.5 py-0.5 text-xs font-semibold ${getViolationStatusBadgeClass(violation.status)}`}
              >
                {getViolationStatusLabel(violation.status)}
              </span>
            </div>
            <button
              type="button"
              onClick={onClose}
              aria-label="Kapat"
              className="rounded-lg p-1.5 text-slate-500 hover:bg-slate-100 hover:text-slate-900"
            >
              <X className="h-5 w-5" />
            </button>
          </div>

          {/* Body */}
          <div className="grid flex-1 grid-cols-1 gap-6 overflow-y-auto p-5 lg:grid-cols-2">
            {/* Evidence Column */}
            <div className="space-y-3">
              <div className="flex items-center justify-between">
                <h3 className="text-xs font-semibold tracking-wider text-slate-500 uppercase">
                  Kanıt Görüntüsü
                </h3>
                {evidenceUrl && (
                  <button
                    type="button"
                    onClick={() => {
                      setLightboxZoom(1);
                      setLightboxOpen(true);
                    }}
                    className="inline-flex items-center gap-1 rounded-md border border-slate-200 bg-slate-50 px-2.5 py-1 text-xs font-medium text-slate-700 hover:bg-slate-100"
                  >
                    <Maximize2 className="h-3.5 w-3.5" />
                    Büyüt
                  </button>
                )}
              </div>

              <div className="relative flex aspect-video w-full items-center justify-center overflow-hidden rounded-xl border border-slate-200 bg-slate-950">
                {evidenceLoading ? (
                  <div className="flex flex-col items-center gap-2 text-slate-400">
                    <Loader2 className="h-7 w-7 animate-spin text-amber-400" />
                    <span className="text-xs">Kanıt yükleniyor...</span>
                  </div>
                ) : evidenceUrl ? (
                  <img
                    src={evidenceUrl}
                    alt="İhlal kanıt görüntüsü"
                    onClick={() => {
                      setLightboxZoom(1);
                      setLightboxOpen(true);
                    }}
                    className="h-full w-full cursor-zoom-in object-contain"
                  />
                ) : (
                  <div className="flex flex-col items-center gap-2 p-4 text-center text-slate-400">
                    <ImageOff className="h-8 w-8 text-slate-500" />
                    <span className="text-xs">
                      {evidenceError ?? 'Bu ihlal için kanıt görüntüsü bulunmuyor.'}
                    </span>
                  </div>
                )}
              </div>

              {/* Audit Metadata */}
              <div className="rounded-xl border border-slate-200 bg-slate-50 p-4 text-xs">
                <h4 className="mb-3 font-semibold tracking-wider text-slate-500 uppercase">
                  Denetim Bilgileri
                </h4>
                <dl className="grid grid-cols-1 gap-2 sm:grid-cols-2">
                  <div>
                    <dt className="text-slate-500">Olay ID (EventId)</dt>
                    <dd className="mt-0.5 break-all font-mono text-[11px] font-medium text-slate-800">
                      {violation.eventId}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">Kamera</dt>
                    <dd className="mt-0.5 font-medium text-slate-800">
                      {violation.cameraName}
                      {violation.cameraIsDeleted && (
                        <span className="ml-1.5 inline-flex items-center rounded bg-slate-200 px-1.5 py-0.5 text-[10px] font-semibold text-slate-700">
                          (Silinmiş)
                        </span>
                      )}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">Tehlikeli Bölge</dt>
                    <dd className="mt-0.5 font-medium text-slate-800">
                      {violation.dangerZoneName ? (
                        <>
                          {violation.dangerZoneName}
                          {violation.dangerZoneIsDeleted && (
                            <span className="ml-1.5 inline-flex items-center rounded bg-slate-200 px-1.5 py-0.5 text-[10px] font-semibold text-slate-700">
                              (Silinmiş)
                            </span>
                          )}
                        </>
                      ) : (
                        '—'
                      )}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">Model Skoru</dt>
                    <dd className="mt-0.5 font-medium text-slate-800">
                      {formatModelScore(violation.violationType, violation.modelScore)}
                      {violation.violationType !== 'DangerZoneEntry' &&
                        violation.modelScoreSubject && (
                          <span className="ml-1 text-[11px] text-slate-500">
                            ({violation.modelScoreSubject})
                          </span>
                        )}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">Gerçekleşme Zamanı</dt>
                    <dd className="mt-0.5 font-medium text-slate-800">
                      {formatDateTimeTr(violation.occurredAtUtc)}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">Sunucu Alım Zamanı</dt>
                    <dd className="mt-0.5 font-medium text-slate-800">
                      {formatDateTimeTr(violation.receivedAtUtc)}
                    </dd>
                  </div>
                </dl>
              </div>
            </div>

            {/* Review Column */}
            <div className="flex flex-col justify-between space-y-4">
              <div className="rounded-xl border border-slate-200 bg-white p-4">
                <h3 className="mb-3 text-xs font-semibold tracking-wider text-slate-500 uppercase">
                  İnceleme Geçmişi
                </h3>
                <dl className="space-y-2 text-xs">
                  <div className="flex justify-between gap-2">
                    <dt className="text-slate-500">İnceleyen:</dt>
                    <dd className="font-medium text-slate-800">
                      {violation.reviewedByUserName ?? 'Henüz incelenmedi'}
                    </dd>
                  </div>
                  <div className="flex justify-between gap-2">
                    <dt className="text-slate-500">İnceleme Tarihi:</dt>
                    <dd className="font-medium text-slate-800">
                      {formatDateTimeTr(violation.reviewedAtUtc)}
                    </dd>
                  </div>
                  {!canReviewViolations && (
                    <div className="pt-2">
                      <dt className="text-slate-500">İnceleme Notları:</dt>
                      <dd className="mt-1 rounded-lg bg-slate-50 p-2.5 text-slate-700">
                        {violation.reviewNotes || 'Not eklenmemiş.'}
                      </dd>
                    </div>
                  )}
                </dl>
              </div>

              {canReviewViolations ? (
                <form
                  onSubmit={handleSaveReview}
                  className="space-y-4 rounded-xl border border-slate-200 bg-slate-50 p-4"
                >
                  <h3 className="text-xs font-semibold tracking-wider text-slate-700 uppercase">
                    İhlal Değerlendirmesi
                  </h3>

                  <div>
                    <label
                      htmlFor="review-status"
                      className="mb-1 block text-xs font-medium text-slate-700"
                    >
                      Durum
                    </label>
                    <select
                      id="review-status"
                      value={status}
                      onChange={(e) => setStatus(e.target.value as ViolationStatus)}
                      className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:ring-2 focus:ring-amber-500/20 focus:outline-none"
                    >
                      {REVIEW_STATUSES.map((s) => (
                        <option key={s} value={s}>
                          {getViolationStatusLabel(s)}
                        </option>
                      ))}
                    </select>
                  </div>

                  <div>
                    <label
                      htmlFor="review-notes"
                      className="mb-1 block text-xs font-medium text-slate-700"
                    >
                      İnceleme Notları
                    </label>
                    <textarea
                      id="review-notes"
                      rows={4}
                      maxLength={1000}
                      value={reviewNotes}
                      onChange={(e) => setReviewNotes(e.target.value)}
                      placeholder="Alınan aksiyon veya değerlendirme notunu yazın..."
                      className="w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm text-slate-900 focus:border-amber-500 focus:ring-2 focus:ring-amber-500/20 focus:outline-none"
                    />
                  </div>

                  {saveError && (
                    <div className="rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-xs text-red-700">
                      {saveError}
                    </div>
                  )}

                  {saveSuccess && (
                    <div className="flex items-center gap-2 rounded-lg border border-emerald-200 bg-emerald-50 px-3 py-2 text-xs font-medium text-emerald-700">
                      <CheckCircle2 className="h-4 w-4 shrink-0" />
                      <span>{saveSuccess}</span>
                    </div>
                  )}

                  <button
                    type="submit"
                    disabled={isSaving}
                    className="w-full rounded-lg bg-slate-900 px-4 py-2.5 text-sm font-semibold text-white transition-colors hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-50"
                  >
                    {isSaving ? 'Kaydediliyor...' : 'İncelemeyi Kaydet'}
                  </button>
                </form>
              ) : (
                <div className="rounded-xl border border-slate-200 bg-slate-50 p-4 text-xs text-slate-500">
                  İzleyici rolüyle bu kayıt yalnızca salt okunur olarak görüntülenebilir.
                </div>
              )}
            </div>
          </div>
        </div>
      </div>

      {/* Fullscreen Zoomable Lightbox */}
      {lightboxOpen && evidenceUrl && (
        <div
          className="fixed inset-0 z-[60] flex flex-col bg-slate-950/95"
          onClick={() => setLightboxOpen(false)}
        >
          <div
            className="flex items-center justify-between border-b border-slate-800 px-4 py-3 text-white"
            onClick={(e) => e.stopPropagation()}
          >
            <div className="text-sm font-medium">
              Kanıt Görüntüsü — {violation.cameraName} ({formatDateTimeTr(violation.occurredAtUtc)})
            </div>
            <div className="flex items-center gap-2">
              <button
                type="button"
                onClick={() => setLightboxZoom((z) => Math.max(1, Number((z - 0.5).toFixed(1))))}
                className="rounded-lg bg-slate-800 p-2 text-slate-200 hover:bg-slate-700"
                title="Uzaklaştır"
              >
                <ZoomOut className="h-4 w-4" />
              </button>
              <span className="min-w-[3.5rem] text-center text-xs font-semibold">
                %{Math.round(lightboxZoom * 100)}
              </span>
              <button
                type="button"
                onClick={() => setLightboxZoom((z) => Math.min(4, Number((z + 0.5).toFixed(1))))}
                className="rounded-lg bg-slate-800 p-2 text-slate-200 hover:bg-slate-700"
                title="Yakınlaştır"
              >
                <ZoomIn className="h-4 w-4" />
              </button>
              <button
                type="button"
                onClick={() => setLightboxOpen(false)}
                className="ml-2 rounded-lg bg-slate-800 p-2 text-slate-200 hover:bg-red-600"
                title="Kapat"
              >
                <X className="h-4 w-4" />
              </button>
            </div>
          </div>

          <div
            className="flex flex-1 items-center justify-center overflow-auto p-4"
            onClick={(e) => e.stopPropagation()}
          >
            <img
              src={evidenceUrl}
              alt="Büyütülmüş kanıt görüntüsü"
              style={{ transform: `scale(${lightboxZoom})`, transformOrigin: 'center center' }}
              className="max-h-full max-w-full object-contain transition-transform duration-150"
            />
          </div>
        </div>
      )}
    </>
  );
};
