import { describe, it, expect, vi, beforeEach } from 'vitest';

vi.mock('~/shared/lib/http/api-client', () => ({
  apiClient: {
    get: vi.fn(),
    post: vi.fn(),
    put: vi.fn(),
    delete: vi.fn(),
  },
}));

const FUNNEL = {
  landingVisitors: [1, 2, 3, 4, 5, 6, 7],
  registerPageVisitors: [0, 1, 0, 1, 0, 1, 0],
  loginPageVisitors: [2, 2, 2, 2, 2, 2, 2],
  completedRegistrations: [1, 1, 1, 1, 1, 1, 1],
  successfulAuthentications: [3, 0, 3, 0, 3, 0, 3],
};

function localToday(at: Date = new Date()): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${at.getFullYear()}-${pad(at.getMonth() + 1)}-${pad(at.getDate())}`;
}

function utcToday(at: Date = new Date()): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${at.getUTCFullYear()}-${pad(at.getUTCMonth() + 1)}-${pad(at.getUTCDate())}`;
}

function instantWhereLocalAndUtcDaysDiffer(): Date {
  for (let hour = 0; hour < 24; hour += 1) {
    const candidate = new Date(Date.UTC(2026, 8, 30, hour, 30, 0));
    if (localToday(candidate) !== utcToday(candidate)) return candidate;
  }
  throw new Error('no instant separates the local day from the UTC day in this zone');
}

function funnelUrl(days: number, today: string): string {
  const params = new URLSearchParams({
    today,
    days: String(days),
    timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
  });
  return `/v1/site-telemetry/funnel?${params.toString()}`;
}

beforeEach(async () => {
  vi.clearAllMocks();
  const { apiClient } = await import('~/shared/lib/http/api-client');
  (apiClient.get as ReturnType<typeof vi.fn>).mockResolvedValue({
    data: { succeeded: true, data: FUNNEL, message: '', actionCode: 0, errors: [] },
  });
});

describe('siteFunnelHttpService.getFunnel — GET /v1/site-telemetry/funnel', () => {
  it('requests the window with the local day and the IANA time zone', async () => {
    const { apiClient } = await import('~/shared/lib/http/api-client');
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await siteFunnelHttpService.getFunnel(7);

    expect(apiClient.get).toHaveBeenCalledWith(funnelUrl(7, localToday()));
  });

  it('sends days=30 for the 30-day window', async () => {
    const { apiClient } = await import('~/shared/lib/http/api-client');
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await siteFunnelHttpService.getFunnel(30);

    expect(apiClient.get).toHaveBeenCalledWith(funnelUrl(30, localToday()));
  });

  it('returns response.data', async () => {
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    const result = await siteFunnelHttpService.getFunnel(7);

    expect(result.succeeded).toBe(true);
    expect(result.data).toEqual(FUNNEL);
  });

  it('sends the LOCAL day, never the UTC day, when the two differ', async () => {
    const instant = instantWhereLocalAndUtcDaysDiffer();
    vi.useFakeTimers({ toFake: ['Date'] });
    try {
      vi.setSystemTime(instant);
      const { apiClient } = await import('~/shared/lib/http/api-client');
      const { siteFunnelHttpService } = await import('../site-funnel-http-service');

      await siteFunnelHttpService.getFunnel(7);

      expect(localToday()).not.toBe(utcToday());
      expect(apiClient.get).toHaveBeenCalledWith(funnelUrl(7, localToday()));
    } finally {
      vi.useRealTimers();
    }
  });

  it('rejects when apiClient.get rejects', async () => {
    const { apiClient } = await import('~/shared/lib/http/api-client');
    (apiClient.get as ReturnType<typeof vi.fn>).mockRejectedValue(new Error('Network error'));
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await expect(siteFunnelHttpService.getFunnel(7)).rejects.toThrow('Network error');
  });
});
