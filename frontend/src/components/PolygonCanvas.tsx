import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Check, RotateCcw, Save, Trash2 } from 'lucide-react';
import type { DangerZoneDto, PolygonPointDto } from '../types/api';

interface RenderRect {
  offsetX: number;
  offsetY: number;
  renderWidth: number;
  renderHeight: number;
}

interface PolygonCanvasProps {
  frameUrl: string | null;
  points: PolygonPointDto[];
  isClosed: boolean;
  existingZones: DangerZoneDto[];
  editingZoneId: string | null;
  onPointsChange: (points: PolygonPointDto[]) => void;
  onClosedChange: (closed: boolean) => void;
  onSave: () => void;
  isSaving: boolean;
}

function clamp01(val: number): number {
  return Math.max(0, Math.min(1, Number(val.toFixed(5))));
}

function computeLetterboxRect(
  containerW: number,
  containerH: number,
  naturalW: number,
  naturalH: number
): RenderRect {
  if (containerW <= 0 || containerH <= 0 || naturalW <= 0 || naturalH <= 0) {
    return { offsetX: 0, offsetY: 0, renderWidth: containerW, renderHeight: containerH };
  }

  const containerAspect = containerW / containerH;
  const imageAspect = naturalW / naturalH;

  if (imageAspect > containerAspect) {
    // Letterboxed top/bottom
    const renderWidth = containerW;
    const renderHeight = containerW / imageAspect;
    const offsetX = 0;
    const offsetY = (containerH - renderHeight) / 2;
    return { offsetX, offsetY, renderWidth, renderHeight };
  } else {
    // Pillarboxed left/right
    const renderHeight = containerH;
    const renderWidth = containerH * imageAspect;
    const offsetX = (containerW - renderWidth) / 2;
    const offsetY = 0;
    return { offsetX, offsetY, renderWidth, renderHeight };
  }
}

export const PolygonCanvas: React.FC<PolygonCanvasProps> = ({
  frameUrl,
  points,
  isClosed,
  existingZones,
  editingZoneId,
  onPointsChange,
  onClosedChange,
  onSave,
  isSaving,
}) => {
  const containerRef = useRef<HTMLDivElement | null>(null);
  const [naturalSize, setNaturalSize] = useState<{ w: number; h: number }>({ w: 1280, h: 720 });
  const [containerSize, setContainerSize] = useState<{ w: number; h: number }>({ w: 0, h: 0 });
  const [draggingIndex, setDraggingIndex] = useState<number | null>(null);

  // Observe container resizes accurately
  useEffect(() => {
    const el = containerRef.current;
    if (!el) return;

    const updateSize = () => {
      const rect = el.getBoundingClientRect();
      setContainerSize({ w: rect.width, h: rect.height });
    };

    updateSize();
    const observer = new ResizeObserver(updateSize);
    observer.observe(el);

    return () => observer.disconnect();
  }, []);

  // Reset natural aspect to 16:9 if frameUrl becomes null
  useEffect(() => {
    if (!frameUrl) {
      setNaturalSize({ w: 1280, h: 720 });
    }
  }, [frameUrl]);

  const renderRect = computeLetterboxRect(
    containerSize.w,
    containerSize.h,
    naturalSize.w,
    naturalSize.h
  );

  const clientToNormalized = useCallback(
    (clientX: number, clientY: number): PolygonPointDto | null => {
      const el = containerRef.current;
      if (!el || renderRect.renderWidth <= 0 || renderRect.renderHeight <= 0) return null;

      const bounds = el.getBoundingClientRect();
      const localX = clientX - bounds.left - renderRect.offsetX;
      const localY = clientY - bounds.top - renderRect.offsetY;

      // Ignore clicks outside the rendered image rectangle when adding points
      if (
        draggingIndex === null &&
        (localX < 0 || localY < 0 || localX > renderRect.renderWidth || localY > renderRect.renderHeight)
      ) {
        return null;
      }

      return {
        x: clamp01(localX / renderRect.renderWidth),
        y: clamp01(localY / renderRect.renderHeight),
      };
    },
    [renderRect, draggingIndex]
  );

  const normalizedToPixel = useCallback(
    (pt: PolygonPointDto) => ({
      px: renderRect.offsetX + pt.x * renderRect.renderWidth,
      py: renderRect.offsetY + pt.y * renderRect.renderHeight,
    }),
    [renderRect]
  );

  const handleSvgClick = (e: React.MouseEvent<SVGSVGElement>) => {
    if (draggingIndex !== null || isClosed) return;
    const pt = clientToNormalized(e.clientX, e.clientY);
    if (!pt) return;
    onPointsChange([...points, pt]);
  };

  const handlePointerMove = (e: React.PointerEvent<SVGSVGElement>) => {
    if (draggingIndex === null) return;
    const pt = clientToNormalized(e.clientX, e.clientY);
    if (!pt) return;
    const updated = points.map((p, idx) => (idx === draggingIndex ? pt : p));
    onPointsChange(updated);
  };

  const handlePointerUp = () => {
    if (draggingIndex !== null) {
      setDraggingIndex(null);
    }
  };

  const handleUndo = () => {
    if (isClosed) {
      onClosedChange(false);
      return;
    }
    if (points.length > 0) {
      onPointsChange(points.slice(0, -1));
    }
  };

  const handleClosePolygon = () => {
    if (points.length >= 3) {
      onClosedChange(true);
    }
  };

  const handleClear = () => {
    onPointsChange([]);
    onClosedChange(false);
  };

  const otherZones = existingZones.filter((z) => z.id !== editingZoneId);

  const toSvgPoints = (pts: PolygonPointDto[]) =>
    pts
      .map((p) => {
        const { px, py } = normalizedToPixel(p);
        return `${px.toFixed(1)},${py.toFixed(1)}`;
      })
      .join(' ');

  return (
    <div className="space-y-3">
      {/* Toolbar */}
      <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-slate-200 bg-slate-50 p-2.5">
        <div className="flex flex-wrap items-center gap-2">
          <button
            type="button"
            onClick={handleUndo}
            disabled={points.length === 0 && !isClosed}
            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-xs font-medium text-slate-700 hover:bg-slate-100 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <RotateCcw className="h-3.5 w-3.5" />
            Geri Al
          </button>
          <button
            type="button"
            onClick={handleClosePolygon}
            disabled={points.length < 3 || isClosed}
            className="inline-flex items-center gap-1.5 rounded-lg border border-amber-300 bg-amber-50 px-3 py-1.5 text-xs font-medium text-amber-800 hover:bg-amber-100 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <Check className="h-3.5 w-3.5" />
            Çokgeni Kapat
          </button>
          <button
            type="button"
            onClick={handleClear}
            disabled={points.length === 0}
            className="inline-flex items-center gap-1.5 rounded-lg border border-slate-300 bg-white px-3 py-1.5 text-xs font-medium text-red-600 hover:bg-red-50 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <Trash2 className="h-3.5 w-3.5" />
            Temizle
          </button>
        </div>

        <div className="flex items-center gap-3">
          <span className="text-xs text-slate-500">
            Köşe Sayısı: <strong className="text-slate-800">{points.length}</strong>
          </span>
          <button
            type="button"
            onClick={onSave}
            disabled={isSaving || points.length < 3}
            className="inline-flex items-center gap-1.5 rounded-lg bg-slate-900 px-3.5 py-1.5 text-xs font-semibold text-white hover:bg-slate-800 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <Save className="h-3.5 w-3.5" />
            {isSaving ? 'Kaydediliyor...' : 'Kaydet'}
          </button>
        </div>
      </div>

      {/* Interactive Canvas */}
      <div
        ref={containerRef}
        className="relative aspect-video w-full overflow-hidden rounded-xl border border-slate-300 bg-slate-950 select-none"
      >
        {frameUrl ? (
          <img
            src={frameUrl}
            alt="Kamera referans karesi"
            onLoad={(e) => {
              const img = e.currentTarget;
              if (img.naturalWidth > 0 && img.naturalHeight > 0) {
                setNaturalSize({ w: img.naturalWidth, h: img.naturalHeight });
              }
            }}
            className="pointer-events-none h-full w-full object-contain"
            draggable={false}
          />
        ) : (
          /* Clean 16:9 reference grid when stream is stopped */
          <div
            className="pointer-events-none absolute bg-slate-900"
            style={{
              left: renderRect.offsetX,
              top: renderRect.offsetY,
              width: renderRect.renderWidth,
              height: renderRect.renderHeight,
              backgroundImage:
                'linear-gradient(to right, rgba(148,163,184,0.12) 1px, transparent 1px), linear-gradient(to bottom, rgba(148,163,184,0.12) 1px, transparent 1px)',
              backgroundSize: '10% 10%',
            }}
          >
            <div className="flex h-full items-center justify-center">
              <span className="rounded-md bg-slate-950/75 px-3 py-1.5 text-xs font-medium text-slate-400">
                Kamera akışı durduruldu — 16:9 normalize referans ızgarası (0.0 – 1.0)
              </span>
            </div>
          </div>
        )}

        {/* SVG Overlay */}
        <svg
          className={`absolute inset-0 h-full w-full ${isClosed ? 'cursor-default' : 'cursor-crosshair'}`}
          onClick={handleSvgClick}
          onPointerMove={handlePointerMove}
          onPointerUp={handlePointerUp}
          onPointerLeave={handlePointerUp}
        >
          {/* Rendered image boundary outline */}
          <rect
            x={renderRect.offsetX}
            y={renderRect.offsetY}
            width={Math.max(0, renderRect.renderWidth)}
            height={Math.max(0, renderRect.renderHeight)}
            fill="none"
            stroke="rgba(255,255,255,0.22)"
            strokeWidth={1}
            strokeDasharray="4 4"
          />

          {/* Existing other zones */}
          {otherZones.map((zone) => {
            if (!zone.polygon || zone.polygon.length < 3) return null;
            const ptsStr = toSvgPoints(zone.polygon);
            const first = normalizedToPixel(zone.polygon[0]);
            return (
              <g key={zone.id} className="pointer-events-none">
                <polygon
                  points={ptsStr}
                  fill={zone.isActive ? 'rgba(56, 189, 248, 0.16)' : 'rgba(148, 163, 184, 0.12)'}
                  stroke={zone.isActive ? '#38bdf8' : '#94a3b8'}
                  strokeWidth={1.5}
                  strokeDasharray={zone.isActive ? undefined : '5 3'}
                />
                <text
                  x={first.px + 6}
                  y={first.py - 6}
                  fill={zone.isActive ? '#bae6fd' : '#cbd5e1'}
                  fontSize="11"
                  fontWeight="600"
                >
                  {zone.name}
                </text>
              </g>
            );
          })}

          {/* Active editing polygon */}
          {points.length >= 2 && (
            isClosed && points.length >= 3 ? (
              <polygon
                points={toSvgPoints(points)}
                fill="rgba(239, 68, 68, 0.25)"
                stroke="#ef4444"
                strokeWidth={2.5}
              />
            ) : (
              <polyline
                points={toSvgPoints(points)}
                fill="none"
                stroke="#f59e0b"
                strokeWidth={2.5}
              />
            )
          )}

          {/* Draggable vertex handles */}
          {points.map((pt, idx) => {
            const { px, py } = normalizedToPixel(pt);
            return (
              <g key={idx}>
                <circle
                  cx={px}
                  cy={py}
                  r={7}
                  fill={draggingIndex === idx ? '#fbbf24' : '#ffffff'}
                  stroke={isClosed ? '#dc2626' : '#d97706'}
                  strokeWidth={2.5}
                  className="cursor-grab active:cursor-grabbing"
                  onPointerDown={(e) => {
                    e.stopPropagation();
                    setDraggingIndex(idx);
                  }}
                  onClick={(e) => e.stopPropagation()}
                />
                <text
                  x={px}
                  y={py - 11}
                  textAnchor="middle"
                  fill="#ffffff"
                  fontSize="10"
                  fontWeight="700"
                  className="pointer-events-none"
                  style={{ textShadow: '0 1px 2px rgba(0,0,0,0.9)' }}
                >
                  {idx + 1}
                </text>
              </g>
            );
          })}
        </svg>
      </div>

      <p className="text-xs text-slate-500">
        Görüntü alanına tıklayarak köşe noktaları ekleyin. Noktaları sürükleyerek konumlarını hassas şekilde
        düzenleyebilirsiniz. Tüm koordinatlar [0, 1] aralığında normalize edilir.
      </p>
    </div>
  );
};
