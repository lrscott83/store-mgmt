import { useState, useEffect, useCallback, useRef } from 'react';
import { useIntl } from 'react-intl';
import { superAdminLoader } from '~/auth/routes/loaders';
import { usageHttpService } from '~/admin/dashboard/lib/services/usage-http-service';
import {
  siteFunnelHttpService,
  type SiteFunnel,
} from '~/admin/dashboard/lib/services/site-funnel-http-service';
import { StoreUsageChart } from '~/admin/dashboard/components/store-usage-chart';
import { Card } from '~/shared/components/ui/card';
import { httpErrorKey } from '~/shared/lib/http/http-error';

export const clientLoader = superAdminLoader;

interface FunnelMetric {
  id: string;
  labelId: string;
  series: keyof SiteFunnel;
}

const FUNNEL_METRICS: readonly FunnelMetric[] = [
  { id: 'landing', labelId: 'ADMIN_DASHBOARD.FUNNEL_LANDING', series: 'landingVisitors' },
  {
    id: 'register-page',
    labelId: 'ADMIN_DASHBOARD.FUNNEL_REGISTER_PAGE',
    series: 'registerPageVisitors',
  },
  { id: 'login-page', labelId: 'ADMIN_DASHBOARD.FUNNEL_LOGIN_PAGE', series: 'loginPageVisitors' },
  {
    id: 'registrations',
    labelId: 'ADMIN_DASHBOARD.FUNNEL_REGISTRATIONS',
    series: 'completedRegistrations',
  },
  {
    id: 'authentications',
    labelId: 'ADMIN_DASHBOARD.FUNNEL_AUTHENTICATIONS',
    series: 'successfulAuthentications',
  },
];

function sumSeries(series: readonly number[]): number {
  return series.reduce((total, value) => total + value, 0);
}

/**
 * A partial or skewed payload (a missing or non-array series) would throw inside
 * `sumSeries` and take the whole dashboard down with it, so the funnel is treated
 * as usable only when all five series are arrays.
 */
function isUsableFunnel(value: SiteFunnel | undefined): value is SiteFunnel {
  if (!value) return false;
  return FUNNEL_METRICS.every((metric) => Array.isArray(value[metric.series]));
}

const DIAS = ['Lun', 'Mar', 'Mié', 'Jue', 'Vie', 'Sáb', 'Dom'];

export function getDiasSemana(today: Date = new Date()): string[] {
  const diaHoy = today.getDay();
  const diaAjustado = diaHoy === 0 ? 6 : diaHoy === 1 ? 0 : diaHoy - 1;
  const result: string[] = [];
  for (let i = 6; i >= 0; i--) {
    result.push(DIAS[(diaAjustado - i + 7) % 7]);
  }
  return result;
}

export function getDias30(today: Date = new Date()): string[] {
  // Real date labels (usage-dashboard-alignment): the backend returns dense
  // buckets ending today, so a static "1".."30" misaligned every label. Same
  // `d-MMM` Spanish format as the profit chart (chart-core formatLabel).
  const MONTHS = ['Ene', 'Feb', 'Mar', 'Abr', 'May', 'Jun', 'Jul', 'Ago', 'Sep', 'Oct', 'Nov', 'Dic'];
  const result: string[] = [];
  for (let i = 29; i >= 0; i--) {
    const d = new Date(today);
    d.setDate(d.getDate() - i);
    result.push(`${d.getDate()}-${MONTHS[d.getMonth()]}`);
  }
  return result;
}

export function AdminDashboardPage() {
  const { formatMessage } = useIntl();
  const [viewType, setViewType] = useState<'7days' | '30days'>('7days');
  const [categories, setCategories] = useState<string[]>([]);
  const [data, setData] = useState<number[]>([]);
  const [ownerNamesPerDay, setOwnerNamesPerDay] = useState<string[][]>([]);
  const [activeStoreCount, setActiveStoreCount] = useState(0);
  const [funnel, setFunnel] = useState<SiteFunnel | undefined>(undefined);
  const [error, setError] = useState<string | undefined>(undefined);
  const requestIdRef = useRef(0);

  const loadData = useCallback(
    async (view: '7days' | '30days') => {
      // Switching the 7/30 filter while a request is in flight starts a second
      // loadData; both must not write state. Only the newest request may land.
      const requestId = ++requestIdRef.current;
      const isStale = () => requestId !== requestIdRef.current;
      setCategories(view === '7days' ? getDiasSemana() : getDias30());
      setData([]);
      setOwnerNamesPerDay([]);
      setActiveStoreCount(0);
      setFunnel(undefined);
      setError(undefined);
      try {
        const res =
          view === '7days'
            ? await usageHttpService.getStoresLastWeek()
            : await usageHttpService.getStoresLastMonth();
        if (isStale()) return;
        if (res.succeeded && res.data) {
          setData(res.data.storeUsagesCountDays);
          setOwnerNamesPerDay(res.data.ownerNamesPerDay ?? []);
          setActiveStoreCount(res.data.activeStoreCount ?? 0);
        }
      } catch (error) {
        if (isStale()) return;
        setError(formatMessage({ id: httpErrorKey(error, 'ADMIN_DASHBOARD.ERROR') }));
      }
      // The funnel is a secondary panel, so it degrades silently on purpose: a
      // failure here must never blank the dashboard the way the usage call above
      // does by setting `error`. Both failure modes — a rejection and a
      // `succeeded: false` envelope — drop the funnel and leave the rest intact.
      try {
        const res = await siteFunnelHttpService.getFunnel(view === '7days' ? 7 : 30);
        if (isStale()) return;
        if (res.succeeded) {
          setFunnel(res.data);
        } else {
          setFunnel(undefined);
        }
      } catch {
        if (isStale()) return;
        setFunnel(undefined);
      }
    },
    [formatMessage],
  );

  const total = data.reduce((sum, value) => sum + value, 0);
  const promedio = data.length > 0 ? total / data.length : 0;
  // Línea horizontal de tiendas activas: ancho proporcional al máximo entre el
  // día más activo del periodo y el conteo actual (evita ancho 0 cuando el
  // conteo supera cualquier día individual).
  const barMax = Math.max(activeStoreCount, ...data, 1);
  const barPercent = Math.min(100, (activeStoreCount / barMax) * 100);
  // Un punto por label de día: valor con fallback 0 y owners alineados por
  // índice con la respuesta del backend (ownerNamesPerDay ?? [] para backends
  // que aún no envían la lista).
  const chartData = categories.map((category, i) => ({
    label: category,
    value: data[i] || 0,
    owners: ownerNamesPerDay[i] ?? [],
  }));
  const usableFunnel = isUsableFunnel(funnel) ? funnel : undefined;

  useEffect(() => {
    loadData('7days');
  }, [loadData]);

  return (
    <div className="space-y-6 p-4">
      <h1 className="text-2xl font-semibold">{formatMessage({ id: 'ADMIN_DASHBOARD.HEADER' })}</h1>
      <section className="rounded border bg-white p-4 shadow-sm">
        <h2 className="mb-4 text-base font-semibold text-gray-700">
          {formatMessage({ id: 'ADMIN_DASHBOARD.TITLE' })}
        </h2>
        <div className="flex gap-2">
          <button
            type="button"
            className={viewType === '7days' ? 'active' : undefined}
            aria-pressed={viewType === '7days'}
            onClick={() => {
              setViewType('7days');
              loadData('7days');
            }}
          >
            {formatMessage({ id: 'ADMIN_DASHBOARD.LAST_7_DAYS' })}
          </button>
          <button
            type="button"
            className={viewType === '30days' ? 'active' : undefined}
            aria-pressed={viewType === '30days'}
            onClick={() => {
              setViewType('30days');
              loadData('30days');
            }}
          >
            {formatMessage({ id: 'ADMIN_DASHBOARD.LAST_30_DAYS' })}
          </button>
        </div>
        {error && <p>{error}</p>}
        {!error && (
          <>
            {/* Línea horizontal con la cantidad de tiendas activas — espejo del
                estilo de tarjeta del dashboard del owner (statistics). */}
            <div className="mt-4">
              <p className="text-sm font-medium text-gray-700">
                {`${formatMessage({ id: 'ADMIN_DASHBOARD.ACTIVE_STORES' })}: ${activeStoreCount}`}
              </p>
              <div
                className="mt-1 h-2 w-full overflow-hidden rounded-full bg-gray-200"
                data-testid="admin-active-stores-bar"
              >
                <div
                  className="h-full rounded-full bg-cyan-500"
                  style={{ width: `${barPercent}%` }}
                />
              </div>
            </div>
            {/* Resumen Total | Promedio, igual que las tablas del dashboard del owner. */}
            <p className="mt-4 text-xs text-gray-500">
              {`${formatMessage({ id: 'ADMIN_DASHBOARD.TOTAL' })}: ${total} | ${formatMessage({ id: 'ADMIN_DASHBOARD.AVERAGE' })}: ${promedio.toFixed(2)}`}
            </p>
            {usableFunnel && (
              <div className="mt-4">
                <Card padding="tight" title={formatMessage({ id: 'ADMIN_DASHBOARD.FUNNEL_TITLE' })}>
                  <div className="grid grid-cols-2 gap-3 md:grid-cols-5">
                    {FUNNEL_METRICS.map((metric) => (
                      <div key={metric.id} className="rounded-md bg-surface-hover px-3 py-2">
                        <div className="text-xs text-text-muted">
                          {formatMessage({ id: metric.labelId })}
                        </div>
                        <div
                          className="text-xl font-semibold"
                          data-testid={`site-funnel-${metric.id}`}
                        >
                          {sumSeries(usableFunnel[metric.series])}
                        </div>
                      </div>
                    ))}
                  </div>
                </Card>
              </div>
            )}
            {/* Gráfica días (X) vs cantidad de usos (Y) — lazy wrapper sobre
                statistics/components/chart-core (único archivo con recharts) +
                fallback de carga + estado vacío. Al hacer click en una barra se
                fijan los nombres de los owners de las tiendas de ese día. */}
            <div className="mt-2">
              <StoreUsageChart
                key={viewType}
                data={chartData}
                loadingMessage={formatMessage({ id: 'GENERAL.LOADING' })}
                emptyMessage={formatMessage({ id: 'STATISTICS.EMPTY_STATE' })}
                noOwnersMessage={formatMessage({ id: 'ADMIN_DASHBOARD.NO_OWNERS' })}
              />
            </div>
          </>
        )}
      </section>
    </div>
  );
}

export default AdminDashboardPage;
