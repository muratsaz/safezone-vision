import React, { useRef, useState } from 'react';
import { ImagePlus, Loader2, ScanSearch, ShieldAlert, ShieldCheck, ShieldQuestion } from 'lucide-react';
import { camerasApi } from '../api/endpoints';
import { ApiError } from '../api/httpClient';
import type { ImageAnalysisPpeDecision, ImageAnalysisResultDto } from '../types/api';
import { getViolationTypeLabel } from '../utils/labels';

interface PhotoAnalyzeCardProps {
  cameraId: string | null;
  cameraName?: string;
}

function renderPpeBadge(label: string, decision: ImageAnalysisPpeDecision) {
  if (decision.status === 'COMPLIANT') {
    return (
      <span className="inline-flex items-center gap-1 rounded-full border border-emerald-200 bg-emerald-50 px-2 py-0.5 text-[11px] font-semibold text-emerald-700">
        <ShieldCheck className="h-3 w-3" />
        {label}: Uyumlu
        {decision.modelScore !== null && ` (${(decision.modelScore * 100).toFixed(0)}%)`}
      </span>
    );
  }
  if (decision.status === 'VIOLATION') {
    return (
      <span className="inline-flex items-center gap-1 rounded-full border border-red-200 bg-red-50 px-2 py-0.5 text-[11px] font-semibold text-red-700">
        <ShieldAlert className="h-3 w-3" />
        {label}: İhlal
        {decision.modelScore !== null && ` (${(decision.modelScore * 100).toFixed(0)}%)`}
      </span>
    );
  }
  return (
    <span className="inline-flex items-center gap-1 rounded-full border border-amber-200 bg-amber-50 px-2 py-0.5 text-[11px] font-semibold text-amber-800">
      <ShieldQuestion className="h-3 w-3" />
      {label}: Belirsiz
    </span>
  );
}

export const PhotoAnalyzeCard: React.FC<PhotoAnalyzeCardProps> = ({ cameraId, cameraName }) => {
  const inputRef = useRef<HTMLInputElement | null>(null);
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [analyzing, setAnalyzing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<ImageAnalysisResultDto | null>(null);

  const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0] ?? null;
    setSelectedFile(file);
    setError(null);
    setResult(null);
  };

  const handleAnalyze = async () => {
    if (!cameraId || !selectedFile) return;
    setAnalyzing(true);
    setError(null);
    try {
      const res = await camerasApi.analyzeImage(cameraId, selectedFile);
      setResult(res);
    } catch (err) {
      setError(
        err instanceof ApiError
          ? err.allErrorMessages.join(' ')
          : 'Fotoğraf analiz edilirken hata oluştu.'
      );
    } finally {
      setAnalyzing(false);
    }
  };

  return (
    <div className="rounded-xl border border-slate-200 bg-white p-4 shadow-2xs">
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <ScanSearch className="h-4.5 w-4.5 text-amber-600" />
          <div>
            <h2 className="text-sm font-bold text-slate-900">Fotoğraf Yükle ve YOLO ile Test Et</h2>
            <p className="text-xs text-slate-500">
              {cameraName
                ? `Seçili fotoğraf "${cameraName}" kamerasının aktif tehlikeli bölgeleri ve KKD modeliyle analiz edilir.`
                : 'Analiz için önce bir kamera seçin.'}
            </p>
          </div>
        </div>
      </div>

      <div className="flex flex-wrap items-center gap-3">
        <input
          ref={inputRef}
          type="file"
          accept="image/jpeg,image/png,image/webp"
          onChange={handleFileChange}
          className="hidden"
        />
        <button
          type="button"
          disabled={!cameraId || analyzing}
          onClick={() => inputRef.current?.click()}
          className="inline-flex items-center gap-2 rounded-lg border border-slate-300 bg-slate-50 px-3.5 py-2 text-xs font-semibold text-slate-700 hover:bg-slate-100 disabled:opacity-50"
        >
          <ImagePlus className="h-4 w-4 text-slate-600" />
          {selectedFile ? selectedFile.name : 'Fotoğraf Seç (.jpg / .png / .webp)'}
        </button>

        <button
          type="button"
          disabled={!cameraId || !selectedFile || analyzing}
          onClick={handleAnalyze}
          className="inline-flex items-center gap-2 rounded-lg bg-[#0f172a] px-4 py-2 text-xs font-semibold text-white hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-50"
        >
          {analyzing ? (
            <>
              <Loader2 className="h-4 w-4 animate-spin text-amber-400" />
              Analiz Ediliyor...
            </>
          ) : (
            <>
              <ScanSearch className="h-4 w-4 text-amber-400" />
              YOLO ile Analiz Et
            </>
          )}
        </button>
      </div>

      {error && (
        <div className="mt-3 rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-xs font-medium text-red-700">
          {error}
        </div>
      )}

      {result && (
        <div className="mt-4 grid grid-cols-1 gap-4 lg:grid-cols-2">
          <div className="overflow-hidden rounded-xl border border-slate-200 bg-slate-950">
            <img
              src={`data:image/jpeg;base64,${result.annotatedImageBase64}`}
              alt="YOLO analiz sonucu"
              className="h-full max-h-[380px] w-full object-contain"
            />
          </div>

          <div className="space-y-3">
            <div className="grid grid-cols-3 gap-2">
              <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
                <div className="text-[11px] text-slate-500">Tespit Edilen Kişi</div>
                <div className="text-base font-bold text-slate-900">{result.personCount}</div>
              </div>
              <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
                <div className="text-[11px] text-slate-500">İhlal Sayısı</div>
                <div className="text-base font-bold text-red-600">{result.violations.length}</div>
              </div>
              <div className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2">
                <div className="text-[11px] text-slate-500">Model Eşiği</div>
                <div className="text-base font-bold text-slate-900">{result.confidenceThreshold}</div>
              </div>
            </div>

            {result.assessments.length === 0 ? (
              <div className="rounded-lg border border-slate-200 bg-slate-50 p-3 text-xs text-slate-600">
                Bu fotoğrafta kişi tespit edilmedi.
              </div>
            ) : (
              <div className="max-h-[290px] space-y-2 overflow-y-auto pr-1">
                {result.assessments.map((person, index) => (
                  <div
                    key={person.trackId}
                    className="rounded-lg border border-slate-200 bg-slate-50/70 p-3 text-xs"
                  >
                    <div className="mb-2 flex items-center justify-between">
                      <span className="font-bold text-slate-800">
                        Kişi #{index + 1} ({person.trackId})
                      </span>
                      {person.violatedZoneNames.length > 0 ? (
                        <span className="rounded-full bg-red-100 px-2 py-0.5 text-[11px] font-semibold text-red-700">
                          Bölge İhlali: {person.violatedZoneNames.join(', ')}
                        </span>
                      ) : (
                        <span className="rounded-full bg-emerald-100 px-2 py-0.5 text-[11px] font-semibold text-emerald-700">
                          Bölge Dışında
                        </span>
                      )}
                    </div>
                    <div className="flex flex-wrap gap-1.5">
                      {renderPpeBadge('Baret', person.helmet)}
                      {renderPpeBadge('Yelek', person.vest)}
                    </div>
                  </div>
                ))}
              </div>
            )}

            {result.violations.length > 0 && (
              <div className="rounded-lg border border-red-200 bg-red-50/70 p-2.5 text-xs text-red-800">
                <strong>Tespit Edilen İhlaller:</strong>{' '}
                {result.violations
                  .map((v) =>
                    v.dangerZoneName
                      ? `${getViolationTypeLabel(v.violationType)} (${v.dangerZoneName})`
                      : getViolationTypeLabel(v.violationType)
                  )
                  .join(' • ')}
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
};
