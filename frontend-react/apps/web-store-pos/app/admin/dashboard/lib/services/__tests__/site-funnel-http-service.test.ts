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

/**
 * The contract string is written out literally on purpose: rebuilding it from the
 * same parts the service uses (URLSearchParams + Intl) would let a change in the
 * service's URL shape be mirrored here, leaving the assertion green.
 *
 * The host time zone is the one genuinely host-dependent part, so the cases that
 * assert a whole URL pin it through `stubTimeZone`; the other case reads the real
 * resolved zone back out of the requested URL.
 */
const FUNNEL_PATH = '/v1/site-telemetry/funnel';

function stubTimeZone(timeZone: string): void {
  vi.spyOn(Intl, 'DateTimeFormat').mockReturnValue({
    resolvedOptions: () => ({ timeZone }),
  } as unknown as Intl.DateTimeFormat);
}

let apiClientGet: ReturnType<typeof vi.fn>;

beforeEach(async () => {
  vi.restoreAllMocks();
  const { apiClient } = await import('~/shared/lib/http/api-client');
  apiClientGet = apiClient.get as ReturnType<typeof vi.fn>;
  apiClientGet.mockReset();
  apiClientGet.mockResolvedValue({
    data: { succeeded: true, data: FUNNEL, message: '', actionCode: 0, errors: [] },
  });
});

describe('siteFunnelHttpService.getFunnel — GET /v1/site-telemetry/funnel', () => {
  it('days=7: requests the seven-day window', async () => {
    stubTimeZone('America/Bogota');
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await siteFunnelHttpService.getFunnel(7, '2026-03-07');

    expect(apiClientGet).toHaveBeenCalledWith(
      `${FUNNEL_PATH}?today=2026-03-07&days=7&timeZone=America%2FBogota`,
    );
  });

  it('days=30: requests the thirty-day window', async () => {
    stubTimeZone('UTC');
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await siteFunnelHttpService.getFunnel(30, '2026-03-07');

    expect(apiClientGet).toHaveBeenCalledWith(
      `${FUNNEL_PATH}?today=2026-03-07&days=30&timeZone=UTC`,
    );
  });

  it('explicit today: forwards the given day verbatim', async () => {
    stubTimeZone('Europe/Madrid');
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await siteFunnelHttpService.getFunnel(7, '2024-02-29');

    expect(apiClientGet).toHaveBeenCalledWith(
      `${FUNNEL_PATH}?today=2024-02-29&days=7&timeZone=Europe%2FMadrid`,
    );
  });

  it('timeZone: sends the host IANA zone resolved at call time', async () => {
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await siteFunnelHttpService.getFunnel(7, '2026-03-07');

    const url = apiClientGet.mock.calls[0][0] as string;
    expect(url).toMatch(/^\/v1\/site-telemetry\/funnel\?today=2026-03-07&days=7&timeZone=.+$/);
    const timeZone = new URLSearchParams(url.split('?')[1]).get('timeZone');
    expect(timeZone).toBeTruthy();
    expect(timeZone).toBe(Intl.DateTimeFormat().resolvedOptions().timeZone);
  });

  it('today defaults to the local day at call time', async () => {
    stubTimeZone('America/Bogota');
    vi.useFakeTimers({ toFake: ['Date'] });
    try {
      // 23:30 LOCAL on 2026-03-07. In a zone ahead of UTC the UTC day is already
      // 2026-03-08; on a UTC host the two coincide — the assertion holds either way.
      vi.setSystemTime(new Date(2026, 2, 7, 23, 30));
      const { siteFunnelHttpService } = await import('../site-funnel-http-service');

      await siteFunnelHttpService.getFunnel(7);

      expect(apiClientGet).toHaveBeenCalledWith(
        `${FUNNEL_PATH}?today=2026-03-07&days=7&timeZone=America%2FBogota`,
      );
    } finally {
      vi.useRealTimers();
    }
  });

  it('localToday derives the local calendar day from LOCAL parts on any host', async () => {
    const { localToday } = await import('../usage-http-service');

    expect(localToday(new Date(2026, 2, 7, 23, 30))).toBe('2026-03-07');
  });

  it('returns response.data', async () => {
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    const result = await siteFunnelHttpService.getFunnel(7, '2026-03-07');

    expect(result.succeeded).toBe(true);
    expect(result.data).toEqual(FUNNEL);
  });

  it('rejects when apiClient.get rejects', async () => {
    apiClientGet.mockRejectedValue(new Error('Network error'));
    const { siteFunnelHttpService } = await import('../site-funnel-http-service');

    await expect(siteFunnelHttpService.getFunnel(7, '2026-03-07')).rejects.toThrow('Network error');
  });
});
