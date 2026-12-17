import React, { useEffect, useRef, useState } from 'react';
import { AlertTriangle, CameraOff, Loader2, RefreshCw } from 'lucide-react';
import { fetchAuthorized, registerLogoutCleanup } from '../api/httpClient';
import type { StreamConnectionState } from '../types/api';

interface MjpegViewerProps {
  cameraId: string | null;
  connectionState: StreamConnectionState;
  className?: string;
  onFrameCaptured?: (objectUrl: string) => void;
}

function findSequence(buffer: Uint8Array, byte1: number, byte2: number, startOffset = 0): number {
  for (let i = startOffset; i < buffer.length - 1; i++) {
    if (buffer[i] === byte1 && buffer[i + 1] === byte2) {
      return i;
    }
  }
  return -1;
}

function concatUint8Arrays(a: Uint8Array, b: Uint8Array): Uint8Array {
  if (a.length === 0) return b;
  const merged = new Uint8Array(a.length + b.length);
  merged.set(a, 0);
  merged.set(b, a.length);
  return merged;
}

export const MjpegViewer: React.FC<MjpegViewerProps> = ({
  cameraId,
  connectionState,
  className = '',
  onFrameCaptured,
}) => {
  const [frameUrl, setFrameUrl] = useState<string | null>(null);
  const [streamDropped, setStreamDropped] = useState(false);
  const [isConnecting, setIsConnecting] = useState(false);
  const [reconnectTrigger, setReconnectTrigger] = useState(0);

  const frameUrlRef = useRef<string | null>(null);
  const prevStateRef = useRef<StreamConnectionState>(connectionState);
  const onFrameCapturedRef = useRef(onFrameCaptured);
  onFrameCapturedRef.current = onFrameCaptured;

  // Reset frame when camera switches
  useEffect(() => {
    if (frameUrlRef.current) {
      URL.revokeObjectURL(frameUrlRef.current);
      frameUrlRef.current = null;
    }
    setFrameUrl(null);
    setStreamDropped(false);
  }, [cameraId]);

  // Auto-reconnect when connectionState returns to 'connected'
  useEffect(() => {
    const prev = prevStateRef.current;
    prevStateRef.current = connectionState;
    if (connectionState === 'connected' && prev !== 'connected') {
      setStreamDropped(false);
      setReconnectTrigger((n) => n + 1);
    }
  }, [connectionState]);

  useEffect(() => {
    if (!cameraId) return;

    // Only attempt to open MJPEG stream when camera is connected or reconnecting
    if (connectionState === 'stopped' || connectionState === 'idle') {
      setIsConnecting(false);
      return;
    }

    const controller = new AbortController();
    let active = true;

    const unregisterLogout = registerLogoutCleanup(() => {
      controller.abort();
    });

    const startStream = async () => {
      setIsConnecting(true);
      try {
        const response = await fetchAuthorized(
          `/api/cameras/${cameraId}/stream/mjpeg`,
          { method: 'GET', signal: controller.signal }
        );

        if (!response.ok || !response.body) {
          if (active && !controller.signal.aborted) {
            setStreamDropped(true);
            setIsConnecting(false);
          }
          return;
        }

        const reader = response.body.getReader();
        let buffer: Uint8Array = new Uint8Array(0);
        setIsConnecting(false);
        setStreamDropped(false);

        while (active && !controller.signal.aborted) {
          const { done, value } = await reader.read();
          if (done) {
            if (active && !controller.signal.aborted) {
              setStreamDropped(true);
            }
            break;
          }

          if (!value || value.length === 0) continue;

          buffer = concatUint8Arrays(buffer, value);

          // Prevent unbounded memory growth if malformed data arrives
          if (buffer.length > 5 * 1024 * 1024) {
            const lastSoi = findSequence(buffer, 0xff, 0xd8, Math.max(0, buffer.length - 512 * 1024));
            buffer = lastSoi >= 0 ? buffer.slice(lastSoi) : new Uint8Array(0);
          }

          // Extract all complete JPEG frames (FF D8 ... FF D9)
          let latestJpeg: Uint8Array | null = null;
          while (true) {
            const soi = findSequence(buffer, 0xff, 0xd8, 0);
            if (soi < 0) {
              // Keep last byte in case 0xFF is split across chunks
              buffer = buffer.length > 1 ? buffer.slice(buffer.length - 1) : buffer;
              break;
            }
            const eoi = findSequence(buffer, 0xff, 0xd9, soi + 2);
            if (eoi < 0) {
              if (soi > 0) {
                buffer = buffer.slice(soi);
              }
              break;
            }

            latestJpeg = buffer.slice(soi, eoi + 2);
            buffer = buffer.slice(eoi + 2);
          }

          if (latestJpeg && active) {
            const copy = new Uint8Array(latestJpeg.byteLength);
            copy.set(latestJpeg);
            const blob = new Blob([copy], { type: 'image/jpeg' });
            const nextUrl = URL.createObjectURL(blob);
            const prevUrl = frameUrlRef.current;
            frameUrlRef.current = nextUrl;
            setFrameUrl(nextUrl);
            setStreamDropped(false);
            if (onFrameCapturedRef.current) {
              onFrameCapturedRef.current(nextUrl);
            }
            if (prevUrl) {
              URL.revokeObjectURL(prevUrl);
            }
          }
        }
      } catch (err) {
        if (active && !(err instanceof DOMException && err.name === 'AbortError')) {
          setStreamDropped(true);
        }
      } finally {
        if (active) {
          setIsConnecting(false);
        }
      }
    };

    void startStream();

    return () => {
      active = false;
      unregisterLogout();
      controller.abort();
    };
  }, [cameraId, connectionState, reconnectTrigger]);

  // Final cleanup on unmount
  useEffect(() => {
    return () => {
      if (frameUrlRef.current) {
        URL.revokeObjectURL(frameUrlRef.current);
        frameUrlRef.current = null;
      }
    };
  }, []);

  const isStaleFrame =
    Boolean(frameUrl) &&
    (connectionState === 'reconnecting' ||
      connectionState === 'disconnected' ||
      streamDropped);

  return (
    <div
      className={`relative flex aspect-video w-full items-center justify-center overflow-hidden rounded-xl bg-slate-950 ${className}`}
    >
      {frameUrl ? (
        <img
          src={frameUrl}
          alt="Canlı kamera görüntüsü"
          className="h-full w-full object-contain select-none"
          draggable={false}
        />
      ) : (
        <div className="flex flex-col items-center justify-center gap-3 p-6 text-center text-slate-400">
          {isConnecting && connectionState === 'connected' ? (
            <>
              <Loader2 className="h-9 w-9 animate-spin text-amber-400" />
              <p className="text-sm font-medium text-slate-200">Video akışına bağlanılıyor...</p>
            </>
          ) : (
            <>
              <CameraOff className="h-10 w-10 text-slate-500" />
              <p className="text-sm font-medium text-slate-300">
                {connectionState === 'reconnecting'
                  ? 'Kamera yeniden bağlanıyor...'
                  : connectionState === 'disconnected'
                    ? 'Kamera bağlantısı kesildi'
                    : 'Canlı görüntü akışı durduruldu'}
              </p>
              <p className="max-w-sm text-xs text-slate-500">
                AI işleyicisi aktif olduğunda canlı video akışı otomatik olarak başlayacaktır.
              </p>
            </>
          )}
        </div>
      )}

      {/* Stale frame overlay */}
      {isStaleFrame && (
        <div className="pointer-events-none absolute inset-x-0 top-0 flex items-center justify-between gap-2 bg-amber-500/95 px-4 py-2.5 text-xs font-semibold text-slate-950 shadow-md">
          <div className="flex items-center gap-2">
            <AlertTriangle className="h-4 w-4 shrink-0" />
            <span>Eski Görüntü — Bağlantı kesildi, son alınan kare gösteriliyor</span>
          </div>
          <button
            type="button"
            onClick={() => setReconnectTrigger((n) => n + 1)}
            className="pointer-events-auto inline-flex items-center gap-1 rounded-md bg-slate-950/15 px-2.5 py-1 text-[11px] font-semibold text-slate-950 hover:bg-slate-950/25"
          >
            <RefreshCw className="h-3 w-3" />
            Yenile
          </button>
        </div>
      )}
    </div>
  );
};
