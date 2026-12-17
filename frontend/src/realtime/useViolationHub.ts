import { useCallback, useEffect, useRef, useState } from 'react';
import {
  HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from '@microsoft/signalr';
import { violationsApi } from '../api/endpoints';
import { buildApiUrl, getAccessToken, registerLogoutCleanup } from '../api/httpClient';
import type { ViolationEventDto } from '../types/api';

export type HubStatus = 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

const MAX_LIVE_ITEMS = 50;

function mergeDeduplicatedByEventId(
  incoming: ViolationEventDto[],
  existing: ViolationEventDto[]
): ViolationEventDto[] {
  const byEventId = new Map<string, ViolationEventDto>();

  // Incoming takes precedence for fresh status/metadata
  for (const item of incoming) {
    byEventId.set(item.eventId, item);
  }
  for (const item of existing) {
    if (!byEventId.has(item.eventId)) {
      byEventId.set(item.eventId, item);
    }
  }

  return Array.from(byEventId.values())
    .sort((a, b) => new Date(b.occurredAtUtc).getTime() - new Date(a.occurredAtUtc).getTime())
    .slice(0, MAX_LIVE_ITEMS);
}

export function useViolationHub(enabled: boolean) {
  const [violations, setViolations] = useState<ViolationEventDto[]>([]);
  const [hubStatus, setHubStatus] = useState<HubStatus>('disconnected');
  const [isLoadingInitial, setIsLoadingInitial] = useState(false);
  const connectionRef = useRef<HubConnection | null>(null);

  const fetchRecentViolations = useCallback(async () => {
    try {
      const page = await violationsApi.getPaged({ page: 1, pageSize: 20 });
      setViolations((prev) => mergeDeduplicatedByEventId(page.items, prev));
    } catch {
      // Non-fatal: keep existing feed
    }
  }, []);

  const updateViolationInFeed = useCallback((updated: ViolationEventDto) => {
    setViolations((prev) =>
      prev.map((item) => (item.eventId === updated.eventId || item.id === updated.id ? updated : item))
    );
  }, []);

  useEffect(() => {
    if (!enabled) {
      setHubStatus('disconnected');
      return;
    }

    let disposed = false;
    setIsLoadingInitial(true);

    fetchRecentViolations().finally(() => {
      if (!disposed) setIsLoadingInitial(false);
    });

    const connection = new HubConnectionBuilder()
      .withUrl(buildApiUrl('/hubs/violations'), {
        accessTokenFactory: () => getAccessToken() ?? '',
      })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 20000])
      .configureLogging(LogLevel.Warning)
      .build();

    connectionRef.current = connection;

    connection.on('ViolationCreated', (event: ViolationEventDto) => {
      if (disposed || !event?.eventId) return;
      setViolations((prev) => mergeDeduplicatedByEventId([event], prev));
    });

    connection.onreconnecting(() => {
      if (!disposed) setHubStatus('reconnecting');
    });

    connection.onreconnected(() => {
      if (disposed) return;
      setHubStatus('connected');
      // Gap recovery: fetch latest 20 violations and deduplicate by eventId
      void fetchRecentViolations();
    });

    connection.onclose(() => {
      if (!disposed) setHubStatus('disconnected');
    });

    const stopConnection = () => {
      if (
        connection.state === HubConnectionState.Connected ||
        connection.state === HubConnectionState.Connecting ||
        connection.state === HubConnectionState.Reconnecting
      ) {
        void connection.stop();
      }
    };

    const unregisterLogout = registerLogoutCleanup(stopConnection);

    setHubStatus('connecting');
    connection
      .start()
      .then(() => {
        if (!disposed) setHubStatus('connected');
      })
      .catch(() => {
        if (!disposed) setHubStatus('disconnected');
      });

    return () => {
      disposed = true;
      unregisterLogout();
      connectionRef.current = null;
      stopConnection();
    };
  }, [enabled, fetchRecentViolations]);

  return {
    violations,
    hubStatus,
    isLoadingInitial,
    refreshFeed: fetchRecentViolations,
    updateViolationInFeed,
  };
}
