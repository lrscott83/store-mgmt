import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import type { BaseResponseModel } from '@store-mgmt/domain';
import type { SiteFunnel } from '~/admin/dashboard/lib/services/site-funnel-http-service';
import esMessages from '~/shared/lib/i18n/es';

vi.mock('~/auth/routes/loaders', () => ({
  superAdminLoader: vi.fn().mockResolvedValue(null),
}));

vi.mock('~/admin/dashboard/lib/services/usage-http-service', () => ({
  localToday: () => '2026-11-29',
  usageHttpService: {
    getStoresLastWeek: vi.fn(),
    getStoresLastMonth: vi.fn(),
  },
}));

vi.mock('~/admin/dashboard/lib/services/site-funnel-http-service', () => ({
  siteFunnelHttpService: {
    getFunnel: vi.fn(),
  },
}));

vi.mock('~/admin/dashboard/components/store-usage-chart', () => ({
  StoreUsageChart: ({ data }: { data: { label: string; value: number }[] }) => (
    <div data-testid="store-usage-chart">{`store-usage-chart(${data.length})`}</div>
  ),
}));

function funnelResponse(funnel: SiteFunnel): BaseResponseModel<SiteFunnel> {
  return { succeeded: true, data: funnel, message: null, actionCode: null, errors: [] };
}

const WEEK = {
  landingVisitors: [1, 2, 3, 4, 5, 6, 7],
  registerPageVisitors: [0, 1, 0, 1, 0, 1, 0],
  loginPageVisitors: [2, 2, 2, 2, 2, 2, 2],
  completedRegistrations: [1, 1, 1, 1, 1, 1, 1],
  successfulAuthentications: [3, 0, 3, 0, 3, 0, 3],
};

const MONTH = {
  landingVisitors: Array.from({ length: 30 }, (_, i) => i + 1),
  registerPageVisitors: Array.from({ length: 30 }, () => 2),
  loginPageVisitors: Array.from({ length: 30 }, () => 3),
  completedRegistrations: Array.from({ length: 30 }, () => 4),
  successfulAuthentications: Array.from({ length: 30 }, () => 5),
};

const STEP = {
  landing: 'ADMIN_DASHBOARD.FUNNEL_LANDING',
  registerPage: 'ADMIN_DASHBOARD.FUNNEL_REGISTER_PAGE',
  loginPage: 'ADMIN_DASHBOARD.FUNNEL_LOGIN_PAGE',
  registrations: 'ADMIN_DASHBOARD.FUNNEL_REGISTRATIONS',
  authentications: 'ADMIN_DASHBOARD.FUNNEL_AUTHENTICATIONS',
};

function Wrapper({ children }: { children: React.ReactNode }) {
  return (
    <IntlProvider messages={esMessages} locale="es" defaultLocale="es">
      {children}
    </IntlProvider>
  );
}

beforeEach(async () => {
  vi.clearAllMocks();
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
    data: { storeUsagesCountDays: Array.from({ length: 30 }, () => 1), activeStoreCount: 5 },
    message: '',
    actionCode: 0,
    errors: [],
  });
  const { siteFunnelHttpService } = await import(
    '~/admin/dashboard/lib/services/site-funnel-http-service'
  );
  vi.mocked(siteFunnelHttpService.getFunnel).mockImplementation(async (days: number) =>
    days === 7 ? funnelResponse(WEEK) : funnelResponse(MONTH),
  );
});

describe('AdminDashboardPage — funnel cells', () => {
  it('renders the five funnel steps with the summed values of the active window', async () => {
    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(screen.getByTestId('site-funnel-landing')).toHaveTextContent('28');
    });
    expect(screen.getByTestId('site-funnel-register-page')).toHaveTextContent('3');
    expect(screen.getByTestId('site-funnel-login-page')).toHaveTextContent('14');
    expect(screen.getByTestId('site-funnel-registrations')).toHaveTextContent('7');
    expect(screen.getByTestId('site-funnel-authentications')).toHaveTextContent('12');

    expect(screen.getByText(esMessages[STEP.landing])).toBeInTheDocument();
    expect(screen.getByText(esMessages[STEP.registerPage])).toBeInTheDocument();
    expect(screen.getByText(esMessages[STEP.loginPage])).toBeInTheDocument();
    expect(screen.getByText(esMessages[STEP.registrations])).toBeInTheDocument();
    expect(screen.getByText(esMessages[STEP.authentications])).toBeInTheDocument();
  });

  it('requests days=30 with the same filter and re-renders the new sums', async () => {
    const { siteFunnelHttpService } = await import(
      '~/admin/dashboard/lib/services/site-funnel-http-service'
    );
    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(siteFunnelHttpService.getFunnel).toHaveBeenCalledWith(7);
    });

    fireEvent.click(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_30_DAYS'] }),
    );

    await waitFor(() => {
      expect(siteFunnelHttpService.getFunnel).toHaveBeenCalledWith(30);
    });
    await waitFor(() => {
      expect(screen.getByTestId('site-funnel-landing')).toHaveTextContent('465');
    });
    expect(screen.getByTestId('site-funnel-registrations')).toHaveTextContent('120');
    expect(screen.getByTestId('site-funnel-authentications')).toHaveTextContent('150');
  });

  it('ignores a stale 7-day funnel response that resolves after the 30-day one', async () => {
    const { siteFunnelHttpService } = await import(
      '~/admin/dashboard/lib/services/site-funnel-http-service'
    );
    let resolveWeek!: (value: BaseResponseModel<SiteFunnel>) => void;
    const weekPending = new Promise<BaseResponseModel<SiteFunnel>>((resolve) => {
      resolveWeek = resolve;
    });
    vi.mocked(siteFunnelHttpService.getFunnel).mockImplementation((days: number) =>
      days === 7 ? weekPending : Promise.resolve(funnelResponse(MONTH)),
    );

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(siteFunnelHttpService.getFunnel).toHaveBeenCalledWith(7);
    });

    fireEvent.click(
      screen.getByRole('button', { name: esMessages['ADMIN_DASHBOARD.LAST_30_DAYS'] }),
    );

    await waitFor(() => {
      expect(screen.getByTestId('site-funnel-landing')).toHaveTextContent('465');
    });

    await act(async () => {
      resolveWeek(funnelResponse(WEEK));
      await weekPending;
    });

    expect(screen.getByTestId('site-funnel-landing')).toHaveTextContent('465');
    expect(screen.getByTestId('site-funnel-registrations')).toHaveTextContent('120');
    expect(screen.getByTestId('site-funnel-authentications')).toHaveTextContent('150');
    expect(screen.getByTestId('site-funnel-landing')).not.toHaveTextContent('28');
    expect(screen.queryByText(esMessages['ADMIN_DASHBOARD.ERROR'])).not.toBeInTheDocument();
  });

  it('keeps the dashboard intact when the funnel call fails', async () => {
    const { siteFunnelHttpService } = await import(
      '~/admin/dashboard/lib/services/site-funnel-http-service'
    );
    vi.mocked(siteFunnelHttpService.getFunnel).mockRejectedValue(new Error('Network error'));

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(screen.getByTestId('admin-active-stores-bar')).toBeInTheDocument();
    });
    expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');
    expect(screen.queryByTestId('site-funnel-landing')).not.toBeInTheDocument();
    expect(screen.queryByText(esMessages['ADMIN_DASHBOARD.ERROR'])).not.toBeInTheDocument();
  });

  it('keeps the dashboard intact when the envelope reports succeeded: false', async () => {
    const { siteFunnelHttpService } = await import(
      '~/admin/dashboard/lib/services/site-funnel-http-service'
    );
    vi.mocked(siteFunnelHttpService.getFunnel).mockResolvedValue({
      succeeded: false,
      data: null,
      message: 'Internal server error',
      actionCode: 500,
      errors: [],
    });

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(siteFunnelHttpService.getFunnel).toHaveBeenCalledWith(7);
    });
    await act(async () => {});

    expect(screen.getByTestId('admin-active-stores-bar')).toBeInTheDocument();
    expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');
    expect(screen.queryByTestId('site-funnel-landing')).not.toBeInTheDocument();
    expect(screen.queryByText(esMessages['ADMIN_DASHBOARD.ERROR'])).not.toBeInTheDocument();
  });

  it('keeps the dashboard intact when the funnel payload is partial', async () => {
    const { siteFunnelHttpService } = await import(
      '~/admin/dashboard/lib/services/site-funnel-http-service'
    );
    vi.mocked(siteFunnelHttpService.getFunnel).mockResolvedValue(
      funnelResponse({
        landingVisitors: [1, 2, 3],
        registerPageVisitors: [1],
      } as unknown as SiteFunnel),
    );

    const { AdminDashboardPage } = await import('../dashboard');
    render(
      <Wrapper>
        <AdminDashboardPage />
      </Wrapper>,
    );

    await waitFor(() => {
      expect(siteFunnelHttpService.getFunnel).toHaveBeenCalledWith(7);
    });
    await act(async () => {});

    expect(screen.getByTestId('admin-active-stores-bar')).toBeInTheDocument();
    expect(screen.getByTestId('store-usage-chart')).toHaveTextContent('store-usage-chart(7)');
    expect(screen.queryByTestId('site-funnel-landing')).not.toBeInTheDocument();
    expect(screen.queryByText(esMessages['ADMIN_DASHBOARD.ERROR'])).not.toBeInTheDocument();
  });
});
