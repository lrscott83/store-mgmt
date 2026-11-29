import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import type { BaseResponseModel } from '@store-mgmt/domain';
import type { SiteFunnel } from '~/admin/dashboard/lib/services/site-funnel-http-service';
import esMessages from '~/shared/lib/i18n/es';

// ─── superAdminLoader mock ────────────────────────────────────────────────────

vi.mock('~/auth/routes/loaders', () => ({
  superAdminLoader: vi.fn().mockResolvedValue(null),
}));

// ─── usageHttpService mock ────────────────────────────────────────────────────

vi.mock('~/admin/dashboard/lib/services/usage-http-service', () => ({
  usageHttpService: {
    getStoresLastWeek: vi.fn(),
    getStoresLastMonth: vi.fn(),
  },
}));

// The stub carries the full BaseResponseModel envelope the service declares, so a
// field added to (or removed from) the real contract breaks this mock at typecheck
// instead of drifting silently behind a partial object literal.
vi.mock('~/admin/dashboard/lib/services/site-funnel-http-service', () => {
  const failedFunnel: BaseResponseModel<SiteFunnel> = {
    succeeded: false,
    data: null,
    message: null,
    actionCode: null,
    errors: [],
  };
  return {
    siteFunnelHttpService: {
      getFunnel: vi.fn().mockResolvedValue(failedFunnel),
    },
  };
});

// ─── StoreUsageChart mock (same pattern as statistics-routes.test.tsx: mocks the
// lazy chart wrapper to keep recharts out of JSDOM; asserts the data contract,
// including the owner names the dashboard aligns per day) ──

vi.mock('~/admin/dashboard/components/store-usage-chart', () => ({
  StoreUsageChart: ({ data }: { data: { label: string; value: number; owners: string[] }[] }) => (
    <div data-testid="store-usage-chart">
      {`store-usage-chart(${data.length})`}
      {data[0]?.owners?.length ? `|owners:${data[0].owners.join(',')}` : ''}
    </div>
  ),
}));

beforeEach(() => {
  vi.clearAllMocks();
});

function Wrapper({ children }: { children: React.ReactNode }) {
  return (
    <IntlProvider messages={esMessages} locale="es" defaultLocale="es">
      {children}
    </IntlProvider>
  );
}

// ═══════════════════════════════════════════════════════════════════════════════
// HELPER — getDiasSemana
// ═══════════════════════════════════════════════════════════════════════════════

describe('getDiasSemana — Sunday edge (2026-06-07)', () => {
  it('returns Mon-first rolling window ending on Dom for a Sunday', async () => {
    const { getDiasSemana } = await import('../dashboard');
    // Local-time constructor (not 'YYYY-MM-DD', which is parsed as UTC midnight): getDiasSemana
    // reads getDay() in LOCAL time, so an ISO-date fixture would shift a day on UTC- zones.
    const result = getDiasSemana(new Date(2026, 5, 7));
    expect(result).toEqual(['Lun', 'Mar', 'Mié', 'Jue', 'Vie', 'Sáb', 'Dom']);
  });
});

describe('getDiasSemana — Monday (2026-06-01)', () => {
  it('returns Mon-first rolling window starting from Tue for a Monday', async () => {
    const { getDiasSemana } = await import('../dashboard');
    // Local-time constructor (see Sunday edge above).
    const result = getDiasSemana(new Date(2026, 5, 1));
    expect(result).toEqual(['Mar', 'Mié', 'Jue', 'Vie', 'Sáb', 'Dom', 'Lun']);
  });
});

describe('getDias30', () => {
  it('returns 30 real date labels (dd-MMM) ending TODAY, oldest first', async () => {
    const { getDias30 } = await import('../dashboard');
    const result = getDias30();
    expect(result).toHaveLength(30);
    // Aligned with the backend's dense buckets: last label = today.
    const MONTHS = ['Ene', 'Feb', 'Mar', 'Abr', 'May', 'Jun', 'Jul', 'Ago', 'Sep', 'Oct', 'Nov', 'Dic'];
    const now = new Date();
    const expectedLast = `${now.getDate()}-${MONTHS[now.getMonth()]}`;
    const dayMinus29 = new Date(now);
    dayMinus29.setDate(dayMinus29.getDate() - 29);
    const expectedFirst = `${dayMinus29.getDate()}-${MONTHS[dayMinus29.getMonth()]}`;
    expect(result[0]).toBe(expectedFirst);
    expect(result[29]).toBe(expectedLast);
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// ACCESS — exports
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — exports', () => {
  it('exports a named loader function', async () => {
    const mod = await import('../dashboard');
    expect(typeof mod.clientLoader).toBe('function');
  });

  it('exports AdminDashboardPage as named export', async () => {
    const mod = await import('../dashboard');
    expect(typeof mod.AdminDashboardPage).toBe('function');
  });

  it('exports AdminDashboardPage as default export', async () => {
    const mod = await import('../dashboard');
    expect(typeof mod.default).toBe('function');
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-1 — render: header + title + both toggle buttons
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — render', () => {
  it('renders header, title, and both toggle buttons', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [1, 2, 3, 4, 5, 6, 7], activeStoreCount: 5 },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(screen.getByText(esMessages['ADMIN_DASHBOARD.HEADER'])).toBeInTheDocument();
    });

    expect(screen.getByText(esMessages['ADMIN_DASHBOARD.TITLE'])).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_7_DAYS'] }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_30_DAYS'] }),
    ).toBeInTheDocument();
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-2 — default 7-day fetch on mount
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — 7-day fetch on mount', () => {
  it('calls getStoresLastWeek on mount and drives the chart with one point per day label', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [10, 20, 30, 40, 50, 60, 70], activeStoreCount: 5 },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(usageHttpService.getStoresLastWeek).toHaveBeenCalledTimes(1);
    });

    // The Categoría/Valor table was removed — the chart receives one point per
    // 7-day label (empty owners when the response has no ownerNamesPerDay).
    await waitFor(() => {
      expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');
    });
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-3 — toggle to 30-day re-fetches
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — 30-day toggle', () => {
  it('calls getStoresLastMonth when 30-day button is clicked', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [1, 2, 3, 4, 5, 6, 7], activeStoreCount: 3 },
      message: '',
      actionCode: 0,
      errors: [],
    });
    vi.mocked(usageHttpService.getStoresLastMonth).mockResolvedValue({
      succeeded: true,
      data: {
        storeUsagesCountDays: Array.from({ length: 30 }, (_, i) => i + 1),
        activeStoreCount: 3,
      },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(usageHttpService.getStoresLastWeek).toHaveBeenCalledTimes(1);
    });

    fireEvent.click(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_30_DAYS'] }),
    );

    await waitFor(() => {
      expect(usageHttpService.getStoresLastMonth).toHaveBeenCalledTimes(1);
    });

    // Chart should now receive 30 points, one per 30-day label
    await waitFor(() => {
      expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(30)');
    });
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-4 — error state
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — error state', () => {
  it('shows ADMIN_DASHBOARD.ERROR when getStoresLastWeek throws', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockRejectedValue(new Error('Network error'));

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(screen.getByText(esMessages['ADMIN_DASHBOARD.ERROR'])).toBeInTheDocument();
    });
  });

  it('shows the connectivity message (GENERAL.OFFLINE) when getStoresLastWeek rejects with a tagged network error', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    // api-client.ts's response interceptor tags `isNetworkError` when the call never
    // reached a server (offline / 30s timeout).
    vi.mocked(usageHttpService.getStoresLastWeek).mockRejectedValue({
      isNetworkError: true,
      message: 'Network Error',
    } as unknown as Error);

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(screen.getByText(esMessages['GENERAL.OFFLINE'])).toBeInTheDocument();
    });
    expect(screen.queryByText(esMessages['ADMIN_DASHBOARD.ERROR'])).not.toBeInTheDocument();
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-5 — activeStoreCount rendered in the horizontal bar
// (REWRITTEN: this test used to pin that activeStoreCount was NOT rendered;
// the dashboard now shows it as the horizontal active-stores bar).
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — activeStoreCount rendered in the horizontal bar', () => {
  it('renders the active store count next to the horizontal bar', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [1, 2, 3, 4, 5, 6, 7], activeStoreCount: 9999 },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(
        screen.getByText(`${esMessages['ADMIN_DASHBOARD.ACTIVE_STORES']}: 9999`),
      ).toBeInTheDocument();
    });
    expect(screen.getByTestId('admin-active-stores-bar')).toBeInTheDocument();
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-7 — Total | Promedio summary line (owner dashboard table parity)
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — Total | Promedio summary line', () => {
  it('shows the sum and the average of the daily counts', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [10, 20, 30, 40, 50, 60, 70], activeStoreCount: 5 },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(
        screen.getByText(
          `${esMessages['ADMIN_DASHBOARD.TOTAL']}: 280 | ${esMessages['ADMIN_DASHBOARD.AVERAGE']}: 40.00`,
        ),
      ).toBeInTheDocument();
    });
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-3 (extended) — toggle back from 30-day to 7-day re-fetches last week
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — toggle back to 7-day', () => {
  it('calls getStoresLastWeek again after toggling 30-day then back to 7-day', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [1, 2, 3, 4, 5, 6, 7], activeStoreCount: 3 },
      message: '',
      actionCode: 0,
      errors: [],
    });
    vi.mocked(usageHttpService.getStoresLastMonth).mockResolvedValue({
      succeeded: true,
      data: {
        storeUsagesCountDays: Array.from({ length: 30 }, (_, i) => i + 1),
        activeStoreCount: 3,
      },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    // Wait for initial 7-day fetch
    await waitFor(() => {
      expect(usageHttpService.getStoresLastWeek).toHaveBeenCalledTimes(1);
    });

    // Toggle to 30-day
    fireEvent.click(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_30_DAYS'] }),
    );
    await waitFor(() => {
      expect(usageHttpService.getStoresLastMonth).toHaveBeenCalledTimes(1);
    });

    // Toggle back to 7-day — getStoresLastWeek must be called a second time
    fireEvent.click(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_7_DAYS'] }),
    );
    await waitFor(() => {
      expect(usageHttpService.getStoresLastWeek).toHaveBeenCalledTimes(2);
    });
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-4b — succeeded:false → empty table, no throw (Angular parity)
//   Angular guards `if (response && response.succeeded)` before consuming data.
//   React must NOT call setData when succeeded is false or data is null.
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — succeeded:false leaves chart with zeroed points', () => {
  it('renders the chart with 7 zero labels when succeeded is false and data is null', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    // The backend really does return `data: null` on a failed response, which the
    // BaseResponseModel type does not admit — hence the cast through the awaited
    // return type rather than a blanket `any`.
    type StoresLastWeekResponse = Awaited<ReturnType<typeof usageHttpService.getStoresLastWeek>>;
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: false,
      data: null,
      message: 'Internal server error',
      actionCode: 0,
      errors: [],
    } as unknown as StoresLastWeekResponse);

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(usageHttpService.getStoresLastWeek).toHaveBeenCalledTimes(1);
    });

    // No error message because no exception was thrown
    expect(screen.queryByText(esMessages['ADMIN_DASHBOARD.ERROR'])).not.toBeInTheDocument();

    // Chart is still rendered (categories are set before fetch) with 7 labels
    expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');

    // No owners are mapped when data is null
    expect(screen.getByTestId('store-usage-chart')).not.toHaveTextContent('|owners:');
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-6 — range-button active state (Angular parity: admin-dashboard.component.html:13-14)
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — range-button active state', () => {
  it('marks the 7-day button active on load, and moves the active state to 30-day on click', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [1, 2, 3, 4, 5, 6, 7], activeStoreCount: 5 },
      message: '',
      actionCode: 0,
      errors: [],
    });
    vi.mocked(usageHttpService.getStoresLastMonth).mockResolvedValue({
      succeeded: true,
      data: {
        storeUsagesCountDays: Array.from({ length: 30 }, (_, i) => i + 1),
        activeStoreCount: 5,
      },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    const btn7 = await screen.findByRole('button', {
      name: esMessages['ADMIN_DASHBOARD.LAST_7_DAYS'],
    });
    const btn30 = screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_30_DAYS'] });

    await waitFor(() => {
      expect(btn7).toHaveAttribute('aria-pressed', 'true');
    });
    expect(btn30).toHaveAttribute('aria-pressed', 'false');

    fireEvent.click(btn30);

    await waitFor(() => {
      expect(btn30).toHaveAttribute('aria-pressed', 'true');
    });
    expect(btn7).toHaveAttribute('aria-pressed', 'false');
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// PAGE-4 (extended) — value||0 fallback when response array is shorter than labels,
// and owner names aligned by index with storeUsagesCountDays.
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — value||0 fallback for missing days', () => {
  it('hands the chart 7 points and maps ownerNamesPerDay by index', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    // Only 3 values for a 7-label window — points 4-7 must exist with value 0.
    // ownerNamesPerDay aligns by index: day 0 has two owners, day 3 has none.
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: {
        storeUsagesCountDays: [10, 20, 30],
        ownerNamesPerDay: [['Ana', 'Beto'], ['Carlos'], [], ['Dana'], [], [], []],
        activeStoreCount: 1,
      },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(usageHttpService.getStoresLastWeek).toHaveBeenCalledTimes(1);
    });

    // The chart always receives one point per label of the active window
    await waitFor(() => {
      expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');
    });

    // Owners of the first day are mapped through to the chart
    expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('|owners:Ana,Beto');
  });
});

// ═══════════════════════════════════════════════════════════════════════════════
// CHART — empty-state contract: even all-zero responses must hand the chart one
// point per label (chart-core draws its own empty message; the wrapper must not
// skip the points).
// ═══════════════════════════════════════════════════════════════════════════════

describe('AdminDashboardPage — store-usage chart all-zero contract', () => {
  it('hands the chart 7 points when every day is zero', async () => {
    const { usageHttpService } = await import('~/admin/dashboard/lib/services/usage-http-service');
    vi.mocked(usageHttpService.getStoresLastWeek).mockResolvedValue({
      succeeded: true,
      data: { storeUsagesCountDays: [0, 0, 0, 0, 0, 0, 0], activeStoreCount: 0 },
      message: '',
      actionCode: 0,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');
    });
  });
});
